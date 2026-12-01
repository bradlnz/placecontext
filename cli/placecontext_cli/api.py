import json
import os
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener

MAX_RESPONSE_BYTES = 8_000_000


class CliError(Exception):
	pass


class NoRedirects(HTTPRedirectHandler):
	def redirect_request(self, req, fp, code, msg, headers, newurl):
		# Never forward the management credential to a different destination.
		return None


class ManagementApi:
	def __init__(self, endpoint, *, authenticated=True):
		self.url = self._endpoint(endpoint)
		self.opener = build_opener(NoRedirects())
		self.key = os.getenv("PLACECONTEXT_API_KEY") if authenticated else None
		if authenticated and (not self.key or self.key != self.key.strip() or not self.key.isascii()
							  or any(ord(char) <= 32 or ord(char) == 127 for char in self.key)):
			raise CliError("Set PLACECONTEXT_API_KEY to a valid management API credential.")

	@staticmethod
	def _endpoint(endpoint):
		if not endpoint or any(ord(char) <= 32 or ord(char) == 127 or char == '\\' for char in endpoint):
			raise CliError("Set PLACECONTEXT_URL to the deployment origin or use --endpoint.")
		try:
			parts = urlsplit(endpoint)
			_ = parts.port
			valid = parts.scheme == "https" or (
				parts.scheme == "http" and parts.hostname in {"localhost", "127.0.0.1", "::1"}
			)
			if (not valid or not parts.hostname or parts.username is not None or parts.password is not None
					or parts.query or parts.fragment or "?" in endpoint or "#" in endpoint
					or parts.path not in ("", "/")):
				raise ValueError
		except ValueError:
			raise CliError("Use a plain HTTPS deployment origin (HTTP is allowed only on local loopback).") from None
		return endpoint.rstrip("/")

	def request(self, method, route, body=None):
		headers = {"Accept": "application/json"}
		if self.key:
			headers["X-Api-Key"] = self.key
		if body is not None:
			headers["Content-Type"] = "application/json"
		req = Request(f"{self.url}{route}", data=body, headers=headers, method=method)
		try:
			with self.opener.open(req, timeout=30) as response:
				data = response.read(MAX_RESPONSE_BYTES + 1)
				if len(data) > MAX_RESPONSE_BYTES:
					raise CliError("The deployment response exceeded the CLI size limit.")
				if response.headers.get_content_type() != "application/json":
					raise CliError("Expected a JSON response from the deployment API.")
		except HTTPError as error:
			hints = {
				401: "Check the management API credential.",
				403: "This credential lacks project access or the required permissions.",
				404: "Check the project ID and whether this server supports the requested API.",
				409: "Definitions changed outside code sync. Review the drift; the CLI will not overwrite it.",
			}
			hint = hints.get(error.code, "Check the deployment API logs for details.")
			raise CliError(f"API returned HTTP {error.code}. {hint}") from None
		except (URLError, TimeoutError, OSError):
			raise CliError("Could not complete the request; check the origin and deployment logs.") from None
		try:
			return json.loads(data)
		except (ValueError, RecursionError):
			raise CliError("The deployment returned invalid JSON.") from None
