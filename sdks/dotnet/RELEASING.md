# Release the .NET SDK to NuGet

The public package is [`PlaceContext.Sdk`](https://www.nuget.org/packages/PlaceContext.Sdk). It targets .NET 10.
Named workflows in SDK 0.2.0 and later require a PlaceContext server that accepts version 2 SDK manifests.

## One-time configuration

1. In [GitHub Environments](https://github.com/bradlnz/placecontext/settings/environments), **create**
   `nuget-release` before using the release workflow. Add an authorised required reviewer, disallow
   admin bypass, and allow deployment only from the tag pattern `sdk-dotnet-v*` (no branches). Enable
   prevention of self-review when a second maintainer is available. Protect the same tag namespace
   with a [tag ruleset](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/about-rulesets);
   limit creation to release maintainers and restrict tag updates or deletion.
2. In [NuGet Trusted Publishing](https://www.nuget.org/account/TrustedPublishing), add a GitHub
   policy under the existing package owner **`bradlnz`**:

   | Setting | Value |
   | --- | --- |
   | Repository owner | `bradlnz` |
   | Repository | `placecontext` |
   | Workflow file | `sdk-nuget-publish.yml` (filename only) |
   | Environment | `nuget-release` |
   | Scope | Push only new package versions |
   | Package pattern | `PlaceContext.Sdk` (no wildcard) |

   See the [official Trusted Publishing instructions](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing).
3. In the **`nuget-release` environment** (not at repository scope), set secret `NUGET_USER` to
   `bradlnz`, the NuGet profile name, not an email address or key. After checking the environment
   protections and trusted publishing policy, set environment variable `NUGET_PUBLISH_ENABLED`
   to `true`. Do not store a NuGet API key in GitHub. The release job exchanges OIDC identity for
   a short-lived key. With no enablement, username, or matching policy, it must not publish.

## Release a new version

1. Update the SDK package version and release notes. Merge the SDK and compatible server changes.
   PRs that touch the .NET SDK or staging code run the package consumer checks without NuGet credentials
   or registry pushes. A staging-only workflow is available separately as **Stage .NET SDK NuGet package**
   on the default branch, or run `python3 sdks/stage-nuget.py /absolute/path/to/new-output-directory`
   from a clean checkout. Its artifact includes a SHA-256 checksum for the package.
2. When ready to publish a **new stable version**, push the tag `sdk-dotnet-vMAJOR.MINOR.PATCH`
   pointing to the corresponding merged commit on `main`. The tag version must exactly match the
   package version. App releases triggered by `v*` do not publish the SDK. **Do not tag or retry
   0.2.0**: it was uploaded manually, and this pipeline rejects that version and older versions.
3. Review the **Release .NET SDK to NuGet** run and its verified package artifact before approving
   `nuget-release`. It checks the artifact checksum and refuses any version already present on
   NuGet.org before authenticating. A race or duplicate push fails rather than being treated as success.
4. Once accepted, wait for NuGet validation and indexing. Confirm the exact version and intended owner
   in the [package listing](https://www.nuget.org/packages/PlaceContext.Sdk), then restore it from
   NuGet.org into a fresh consumer. Do not rerun a push just because indexing takes time. Published
   versions cannot be replaced; fix issues in a new version and unlist a faulty version if needed.
