# Releasing the Python SDK

The Python distribution name and import are both `placecontext`. GitHub Actions builds a wheel and an sdist from `sdks/python/pyproject.toml`, checks their metadata, and installs the exact wheel into a fresh environment to run the order workflow example. Only the two verified distributions are uploaded to PyPI. No API token is stored in GitHub.

## One-time configuration

1. In `bradlnz/placecontext`, create the GitHub environment **`pypi-release`**. Add required reviewers, restrict deployment to the tag pattern `sdk-python-v*`, and disallow administrator bypass. Turn on **Prevent self-review** if an independent reviewer is available. Restrict creation and modification of these tags to release maintainers with a repository ruleset. Keep publishing disabled if required-reviewer protection isn't available on the repository's plan.
2. In the PyPI owner's [publishing settings](https://pypi.org/manage/account/publishing/), add a [pending GitHub Trusted Publisher](https://docs.pypi.org/trusted-publishers/creating-a-project-through-oidc/) for the first release using these exact values:

   | Field | Value |
   | --- | --- |
   | PyPI project name | `placecontext` |
   | Owner | `bradlnz` |
   | Repository | `placecontext` |
   | Workflow filename | `sdk-pypi-publish.yml` |
   | Environment | `pypi-release` |

   A pending publisher does not reserve the name. PyPI creates the public project on the first successful upload and converts the pending publisher into a regular one. If the project already belongs to you, add the publisher from the project's publishing settings instead.
3. After verifying the required reviewer and tag restrictions, set **`PYPI_PUBLISH_ENABLED=true`** in the **`pypi-release` environment's** variables only. Do not set it at the repository or organization level. To pause publishing, remove the variable or set it to `false`.

## Release a version

1. Merge the stable version change to `main`. From a reviewed commit on `main`, create and push the exact tag `sdk-python-vMAJOR.MINOR.PATCH` matching `project.version` (for example, `sdk-python-v0.2.0`). A tag push verifies and archives the distributions; it does not publish.
2. Review the verification run. If you intend to make the package public, manually dispatch the release workflow on that exact tag with `publish=true`. Leave the default `false` for an artifact-only run. For example, after authorization:

   ```sh
   gh workflow run sdk-pypi-publish.yml --repo bradlnz/placecontext --ref sdk-python-v0.2.0 -f publish=true
   ```

3. Review the new run and approve the protected `pypi-release` deployment in GitHub. Only then can the publish job obtain an OIDC token and upload its verified artifacts. Check the version and files on [PyPI](https://pypi.org/project/placecontext/) and confirm `python -m pip install placecontext==0.2.0` succeeds in a fresh environment (substitute the released version).

PyPI disallows replacing uploaded files. If only one file publishes, inspect the PyPI release and fix the cause before attempting a recovery. Don't move a published release tag or retry by blindly skipping existing files.
