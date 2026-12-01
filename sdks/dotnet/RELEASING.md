# Stage and publish the .NET SDK

The public target is `PlaceContext.Sdk` on NuGet.org. The package targets .NET 10.
SDK 0.2.0 named workflows require a PlaceContext server that accepts version 2 SDK manifests.

1. Review and merge the matching SDK and server changes before staging a public release.
   Run **Stage .NET SDK NuGet package** on the default branch, or from a clean checkout of that commit run:

   ```sh
   python3 sdks/stage-nuget.py /absolute/path/to/new-output-directory
   ```

   The staging job does not publish. It checks the embedded repository commit, license and README,
   restores the exact package from an isolated local feed into an independent consumer, and verifies the
   named route manifest and a sample invocation. Download the workflow artifact for the chosen commit,
   extract it, and use `sha256sum -c SHA256SUMS` inside its directory.
2. Confirm the package ID and version at [NuGet.org](https://www.nuget.org/packages/PlaceContext.Sdk).
   An absent listing is not a reservation. For a first release, select the intended owning account or
   organization, then upload the verified `.nupkg` using the signed-in [NuGet upload page](https://www.nuget.org/packages/manage/upload).
   Review the package ID, version, license, README preview, and owner before manually submitting.
   See the [official publishing instructions](https://learn.microsoft.com/en-us/nuget/nuget-org/publish-a-package).
3. If publishing via CLI instead, use the owner's short-lived publish key with **Push new packages and
   package versions** scoped to the exact `PlaceContext.Sdk` pattern. Supply it securely as
   `NUGET_API_KEY` (.NET SDK 10.0.300 or newer), not in chat, tickets, source, command arguments or logs.
   After checksum verification, the owner can run:

   ```sh
   dotnet nuget push PlaceContext.Sdk.0.2.0.nupkg --source https://api.nuget.org/v3/index.json
   ```

4. Wait for NuGet validation and indexing. Verify the exact version is listed under the intended owner,
   then restore it into a new consumer from NuGet.org with clean package caches and verify its manifest.
   Package versions cannot be overwritten. A bad version needs a corrected new version and, if appropriate, an unlist.

The SDK staging workflow does not configure trusted publishing, create a tag, publish a release, or
hold NuGet credentials. It is independent of the application's release workflow.
