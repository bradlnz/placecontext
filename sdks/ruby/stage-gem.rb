require 'digest'
require 'fileutils'
require 'json'
require 'open3'
require 'optparse'
require 'rbconfig'
require 'rubygems/package'
require 'tmpdir'

def verify_consumer(gem_file, spec, work)
	cache = File.join(work, 'installed')
	env = { 'GEM_HOME' => cache, 'GEM_PATH' => cache, 'RUBYOPT' => nil }
	system(env, 'gem', 'install', '--norc', '--local', '--no-document', gem_file, chdir: work, exception: true)
	source = File.read(File.expand_path('../examples/orders.rb', __dir__))
	replacement = <<~CODE
		gem #{spec.name.inspect}, #{("= " + spec.version.to_s).inspect}
		require 'placecontext'
		loaded = Gem.loaded_specs.fetch('placecontext')
		expected = File.realpath(File.join(loaded.full_gem_path, 'lib', 'placecontext.rb'))
		unless File.realpath(loaded.full_gem_path).start_with?(File.realpath(ENV.fetch('GEM_HOME')) + File::SEPARATOR) &&
			$LOADED_FEATURES.include?(expected) && defined?(PlaceContext::QueueClient)
			abort 'Expected the SDK library restored from the candidate gem'
		end
	CODE
	unless source.sub!(/\Arequire_relative '\.\.\/ruby\/lib\/placecontext'/, replacement)
		abort 'Consumer must load the candidate gem, not the SDK source directory'
	end
	File.write(File.join(work, 'orders.rb'), source)
	manifest, status = Open3.capture2(env, RbConfig.ruby, 'orders.rb', 'manifest', chdir: work)
	abort 'Consumer could not generate a manifest' unless status.success?
	manifest = JSON.parse(manifest)
	steps = manifest.fetch('workflows').find { |flow| flow['key'] == 'order' }.fetch('steps')
	expected = [%w[prepare review], %w[review approval], %w[approval complete], %w[complete $end], %w[decline $end]]
	unless manifest.fetch('version') == 2 && steps.map { |s| s.values_at('key', 'nextStep') } == expected &&
		steps.fetch(3).values_at('when', 'elseStep') == %w[eq:approved:true decline]
		abort 'Consumer did not emit the expected named workflow routes'
	end
	output, status = Open3.capture2(env, RbConfig.ruby, 'orders.rb', 'invoke', 'prepare', chdir: work,
		stdin_data: '{"customer":"Grace","quantity":3}')
	unless status.success? && JSON.parse(output) == { 'customer' => 'Grace', 'quantity' => 3 }
		abort 'Consumer job did not return the expected result'
	end
end

tag = nil
OptionParser.new do |options|
	options.banner = 'Usage: ruby sdks/ruby/stage-gem.rb OUTPUT [--release-tag TAG]'
	options.on('--release-tag TAG') { |value| tag = value }
end.parse!
abort 'Choose one new or empty output directory' unless ARGV.length == 1
out = File.expand_path(ARGV.fetch(0))
if File.exist?(out) && !(File.directory?(out) && Dir.empty?(out))
	abort 'Choose a new or empty output directory'
end
spec = Gem::Specification.load(File.join(__dir__, 'placecontext.gemspec'))
abort 'Expected the placecontext gemspec' unless spec&.name == 'placecontext'
version = spec.version.to_s
if tag && (!/\Asdk-ruby-v(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z/.match?(tag) ||
		tag != "sdk-ruby-v#{version}")
	abort "Ruby SDK release tag must be sdk-ruby-v#{version}, and the gemspec must use a stable MAJOR.MINOR.PATCH version"
end
Dir.mktmpdir('placecontext-rubygems-') do |work|
	gem_name = "#{spec.name}-#{version}.gem"
	gem_file = File.join(work, gem_name)
	system('gem', 'build', 'placecontext.gemspec', '--output', gem_file, chdir: __dir__, exception: true)
	package = Gem::Package.new(gem_file)
	unless package.spec.full_name == spec.full_name && package.spec.license == 'Apache-2.0' &&
		package.contents.sort == %w[LICENSE NOTICE README.md lib/placecontext.rb lib/placecontext/queue_client.rb]
		abort 'Unexpected candidate gem metadata or files'
	end
	verify_consumer(gem_file, spec, work)
	FileUtils.mkdir_p(out)
	FileUtils.cp(gem_file, out)
	File.write(File.join(out, 'SHA256SUMS'), "#{Digest::SHA256.file(gem_file).hexdigest}  #{gem_name}\n")
	puts "Verified #{gem_name} in an isolated consumer. Nothing was published."
end
