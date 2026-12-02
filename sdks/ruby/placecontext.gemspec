Gem::Specification.new do |spec|
  spec.name = 'placecontext'
  spec.version = '0.4.0'
  spec.summary = 'Code-first jobs and workflows for PlaceContext'
  spec.authors = ['PlaceContext']
  spec.files = ['lib/placecontext.rb', 'lib/placecontext/queue_client.rb', 'README.md', 'LICENSE']
  spec.license = 'MIT'
  spec.homepage = 'https://github.com/bradlnz/placecontext'
  spec.metadata['documentation_uri'] = 'https://github.com/bradlnz/placecontext/tree/main/sdks/ruby#placecontext-sdk-for-ruby'
  spec.metadata['source_code_uri'] = 'https://github.com/bradlnz/placecontext/tree/main/sdks/ruby'
  spec.description = 'Declare workflows, queues and agent profiles, then execute jobs in your own application with PlaceContext orchestration.'
  spec.required_ruby_version = '>= 3.1'
end
