import argparse
import os
from pathlib import Path
import sys

import yaml

from .api import CliError, ManagementApi
from .documents import OPTIONAL_DEFINITIONS, fields, manifest_body, project_id, project_inventory, read_manifest


def _parser():
	parser = argparse.ArgumentParser(prog="placecontext", description="Manage repository definitions for a PlaceContext deployment.")
	parser.add_argument("--endpoint", default=os.getenv("PLACECONTEXT_URL"), help="HTTPS deployment origin (or PLACECONTEXT_URL)")
	groups = parser.add_subparsers(dest="group", required=True)
	deployment = groups.add_parser("deployment", help="Check server liveness")
	deployment.add_subparsers(dest="action", required=True).add_parser("status", help="GET the deployment liveness probe")
	project = groups.add_parser("project", help="Read project metadata")
	export = project.add_subparsers(dest="action", required=True).add_parser("export", help="Export redacted project, job and workflow topology YAML")
	export.add_argument("--project", required=True, metavar="UUID")
	export.add_argument("--output", type=Path, help="Create a new file; otherwise write to stdout")
	code = groups.add_parser("code", help="Validate or sync an SDK code manifest")
	code_actions = code.add_subparsers(dest="action", required=True)
	code_actions.add_parser("validate", help="Check local YAML shape, not server state").add_argument("manifest")
	jobs = groups.add_parser("jobs", help="Push SDK-attached job definitions")
	jobs_actions = jobs.add_subparsers(dest="action", required=True)
	for action in (code_actions.add_parser("apply", help="Sync SDK definitions without forcing an overwrite"),
				   jobs_actions.add_parser("push", help="Sync a jobs-only SDK manifest without forcing an overwrite")):
		action.add_argument("manifest")
		action.add_argument("--project", required=True, metavar="UUID")
		action.add_argument("--confirm", action="store_true", help="Explicitly allow this command to update code-managed definitions")
	return parser


def _export(api, args):
	target = project_id(args.project)
	result = project_inventory(api.request("GET", f"/api/v1/projects/{target}/definition-inventory"), target)
	# Stable resource order and no timestamp: repeated reads produce clean Git diffs.
	output = yaml.safe_dump(result, sort_keys=False, allow_unicode=True)
	if args.output:
		try:
			with args.output.open("x", encoding="utf-8") as stream:
				stream.write(output)
		except OSError:
			raise CliError("Could not create the output file; existing files are never replaced.") from None
	else:
		print(output, end="")


def _apply(api, target, manifest, body):
	result = fields(api.request("POST", f"/api/v1/projects/{target}/code/sync?overwrite=false", body),
					(("package", str), ("items", list)))
	statuses = {"created": 0, "updated": 0, "unchanged": 0}
	for item in result["items"]:
		status = fields(item, (("status", str),))["status"]
		if status not in statuses:
			raise CliError("The sync request was sent, but the outcome is unrecognized. Check the server before retrying.")
		statuses[status] += 1
	expected_count = sum(len(manifest.get(name) or []) for name in ("jobs", "workflows", *OPTIONAL_DEFINITIONS))
	if result["package"] != manifest["package"] or sum(statuses.values()) != expected_count:
		raise CliError("The sync request was sent, but the response does not match it. Check the server before retrying.")
	print(", ".join(f"{count} {status}" for status, count in statuses.items()))


def main(argv=None):
	args = _parser().parse_args(argv)
	try:
		if args.group in ("code", "jobs"):
			manifest = read_manifest(args.manifest)
			body = manifest_body(manifest)
			if args.action == "validate":
				print("YAML shape is valid. Server compatibility and workflow semantics were not checked.")
				return 0
			if args.group == "jobs" and (not manifest["jobs"] or any(manifest.get(name) for name in ("workflows", *OPTIONAL_DEFINITIONS))):
				raise CliError("jobs push requires at least one job and no workflows, queues or agents; use code apply for complete manifests.")
			if not args.confirm:
				raise CliError("Nothing sent. Add --confirm to sync the authored manifest.")
			_apply(ManagementApi(args.endpoint), project_id(args.project), manifest, body)
		elif args.group == "project":
			_export(ManagementApi(args.endpoint), args)
		else:
			if ManagementApi(args.endpoint, authenticated=False).request("GET", "/healthz") != "ok":
				raise CliError("The deployment did not pass the liveness probe.")
			print("PlaceContext liveness probe: ok")
	except (CliError, RecursionError) as error:
		if isinstance(error, RecursionError):
			error = "The document exceeded supported nesting limits."
		print(f"placecontext: {error}", file=sys.stderr)
		return 1
	return 0


if __name__ == "__main__":
	raise SystemExit(main())
