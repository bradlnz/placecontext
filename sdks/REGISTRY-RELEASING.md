# npm and Maven Central releases

[Submit npm and Maven SDK releases](../.github/workflows/sdk-registry-publish.yml)
runs from `main` and takes the full, reviewed source SHA and exact stable version.
Verification has no publishing credentials. The protected publishing jobs submit
for review only when `submit` is explicitly selected; neither job makes the
artifacts public on its own. Leave `submit` unchecked for a verification-only run.

## npm (`@placecontext/sdk`)

1. Confirm the maintainer controls the `placecontext` scope and has 2FA. For the
   first release, download the matching checked tarball and `SHA256SUMS` from the
   staging workflow. An authorised scope owner, signed into the npm CLI, runs
   `sha256sum -c SHA256SUMS`, then
   `npm stage publish ./placecontext-sdk-VERSION.tgz --access public --ignore-scripts`.
   Review and approve the staged release with 2FA. Do not create a persistent
   CI token for bootstrapping the scope or package.
2. Set the package's [trusted publisher](https://docs.npmjs.com/trusted-publishers/)
   to GitHub Actions: owner `bradlnz`, repository `placecontext`, workflow
   `sdk-registry-publish.yml`, environment `npm-release`, stage-only permission.
   Configure the GitHub `npm-release` environment for the `main` deployment
   branch and required review, then set `NPM_PUBLISH_ENABLED=true` there.
   Validate the new trust configuration within npm's first-publish window,
   with the next approved release. The workflow doesn't use an npm token.
3. For subsequent releases dispatch from `main` with SDK `node` and `submit` enabled. Approve the
   GitHub deployment and then the actual package in npm staging with 2FA.
   Check the exact version with `npm view @placecontext/sdk@VERSION version`.

## Maven Central (`io.placecontext:placecontext-sdk`)

1. Confirm `io.placecontext` is verified in [Central Portal](https://central.sonatype.com/publishing/namespaces).
   Keep the established coordinates. Arrange a project signing key and
   [make its public key resolvable](https://central.sonatype.org/publish/requirements/gpg/).
   Use the primary fingerprint of a dedicated, signing-capable project key,
   not a signing subkey. Before the first live submission, retrieve the
   public key from a Sonatype-supported keyserver into a fresh keyring.
   Compare its full primary fingerprint and use it to verify a local test
   signature produced by the same signing key.
2. Configure the protected GitHub `maven-release` environment for the `main`
   deployment branch and required review. Save separate environment secrets
   `CENTRAL_USERNAME` and `CENTRAL_PASSWORD` (the Central Portal user token
   pair, not the site password), `MAVEN_SIGNING_KEY` (armored private project
   signing key) and its `MAVEN_SIGNING_PASSPHRASE`. Set the environment variables
   `MAVEN_SIGNING_FINGERPRINT` (full hex key fingerprint) and, once configured,
   `MAVEN_PUBLISH_ENABLED=true`. Enter secret values directly into GitHub.
3. Dispatch from `main` with SDK `java` and `submit` enabled. After GitHub approval the workflow
   assembles signed binary, sources, Javadoc and POM plus checksums, then submits
   a user-managed deployment. Review the deployment ID and validation status in
   [Central Portal](https://central.sonatype.com/publishing/deployments) before
   publishing. Verify the version from Maven Central with a clean consumer.

Do not retry a submission after an uncertain registry response without checking
the registry's staging or deployment list for the exact version first. For
the other SDKs, use the [main release guide](README.md#packages).
