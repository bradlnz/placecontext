Gem::Specification.new do |spec|
  spec.name = 'placecontext'
  spec.version = '0.5.0'
  spec.summary = 'Run Ruby jobs in self-hosted PlaceContext workflows'
  spec.authors = ['PlaceContext']
  spec.files = ['lib/placecontext.rb', 'lib/placecontext/queue_client.rb', 'README.md', 'LICENSE', 'NOTICE']
  spec.license = 'Apache-2.0'
  spec.homepage = 'https://github.com/bradlnz/placecontext'
  spec.metadata['documentation_uri'] = 'https://github.com/bradlnz/placecontext/tree/main/sdks/ruby#placecontext-sdk-for-ruby'
  spec.metadata['source_code_uri'] = 'https://github.com/bradlnz/placecontext/tree/main/sdks/ruby'
  spec.description = <<~TEXT
    PlaceContext is a self-hosted workflow engine for platform teams. Use this gem
    to define jobs and named workflow steps in Ruby and run them in your own
    application. PlaceContext routes between steps, persists waits, and records
    human approvals and agent decisions. Job outputs become inputs for later steps.

    The SDK can read the full workflow input, define agents and intake queues, and
    submit messages to an existing queue with a stable idempotency key. It requires
    Ruby 3.1 or newer. Inspect or invoke a job locally without a server. To run a
    connected worker, provide a compatible PlaceContext server, project ID and key.

    The Documentation link has a copy-paste Ruby quickstart and an animated
    walkthrough of the workflow editor, an approval, and the run output.
  TEXT
  spec.required_ruby_version = '>= 3.1'
end
