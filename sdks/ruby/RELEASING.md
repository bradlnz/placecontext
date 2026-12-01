# Release the Ruby SDK to RubyGems.org

The public gem name is `placecontext`. The gemspec defines the version; server release
tags (`v*`) never publish this gem.

## One-time setup

1. In the RubyGems.org **bradlnz** account, set up a **Pending Trusted Publisher**
   for the first release. Enter gem `placecontext`, GitHub owner `bradlnz`, repository
   `placecontext`, workflow filename `sdk-rubygems-publish.yml`, and environment
   `rubygems-release`. Leave the reusable workflow fields blank. See the
   [RubyGems Trusted Publishing instructions](https://guides.rubygems.org/trusted-publishing/#pushing-a-new-gem-with-a-trusted-publisher).
2. Before enabling publishing, [create the GitHub environment](https://github.com/bradlnz/placecontext/settings/environments)
   named `rubygems-release`. Allow deployments only from the tag pattern `sdk-ruby-v*`
   (no branches), add the repository owner `bradlnz` as a required reviewer,
   and disable administrator bypass. Prevent self-review if another authorised
   reviewer is available.
   Protect the same tag namespace with a ruleset that restricts creation, updates and deletion.
3. In **that environment** (not in repository variables), set `RUBYGEMS_OWNER_ID`
   to the **numeric RubyGems account ID** shown on the Pending Trusted Publishers page.
   It is not a GitHub account ID and is only used for the first release.
   After confirming the protections and publisher configuration, set
   `RUBYGEMS_PUBLISH_ENABLED=true`. Do not configure an API token or key.

## Release a new version

1. Merge the reviewed SDK changes and exact gemspec version into `main`.
   Relevant pull requests build and install the gem into an isolated local consumer
   and verify the named routes and sample invocation. This never publishes.
   To perform the same staging locally, run:

   ```sh
   ruby sdks/ruby/stage-gem.rb /absolute/path/to/new-output-directory
   ```

2. After reviewing the version, push `sdk-ruby-vMAJOR.MINOR.PATCH` from the corresponding
   merged commit. Tag pushes **only verify** the gem. They do not publish it.
3. Review the tag run and package checksum. To publish, dispatch **Release Ruby SDK
   to RubyGems** on that exact tag and set `publish=true`. For example, if the gemspec
   still declares `0.2.0` and the existing tag was reviewed:

   ```sh
   gh workflow run sdk-rubygems-publish.yml --ref sdk-ruby-v0.2.0 -f publish=true
   ```

   The reviewer must approve the `rubygems-release` deployment. The job verifies the
   artifact checksum and rejects a duplicate release before requesting short-lived
   credentials. The first successful push converts the pending publisher into a
   trusted publisher for the gem.
4. Verify the exact version at [RubyGems.org](https://rubygems.org/gems/placecontext)
   and install it into a fresh consumer from the public registry. Do not retry a push
   just because the public listing is catching up.
