require 'minitest/autorun'
require 'placecontext'

class FunctionInputTest < Minitest::Test
	def test_full_input_is_a_detached_snapshot_with_shallow_defaults
		defaults = { region: 'AU', nullable: 'default', nested: { 'discarded' => true } }
		payload = { 'nullable' => nil, 'nested' => { 'sites' => [{ 'name' => 'Example' }] }, 'function_input' => 'ordinary' }
		app = PlaceContext::App.new('reports')
		app.job('prepare', defaults: defaults) do |function_input:|
			assert_instance_of PlaceContext::FunctionInput, function_input
			copy = function_input.data
			copy['nested']['sites'][0]['name'].replace('Changed')
			copy.delete('nullable')
			function_input.data
		end

		assert_equal payload.merge('region' => 'AU'), app.invoke('prepare', payload)
		assert_equal 'Example', payload['nested']['sites'][0]['name']
		job = app.manifest.fetch(:jobs).first
		assert_empty job.fetch(:parameters)
		refute job.fetch(:defaults).key?(:function_input)
	end

	def test_empty_object_without_schema
		app = PlaceContext::App.new('reports')
		app.job('prepare') { |function_input:| function_input.data }
		assert_equal({}, app.invoke('prepare', {}))
	end

	def test_explicit_legacy_parameter_keeps_named_value
		app = PlaceContext::App.new('reports')
		app.job('prepare', parameters: [{ name: 'function_input' }]) { |function_input:| function_input }
		assert_equal 'legacy', app.invoke('prepare', { 'function_input' => 'legacy' })
		assert_equal [{ name: 'function_input' }], app.manifest.fetch(:jobs).first.fetch(:parameters)
		assert_raises(ArgumentError) { app.invoke('prepare', {}) }
	end

	def test_optional_injection_preserves_conventional_keyword_binding
		app = PlaceContext::App.new('reports')
		app.job('prepare', parameters: [{ name: 'address' }]) do |address:, function_input: nil, cancellation:|
			[address, function_input.data.fetch('address'), cancellation.cancelled?]
		end
		assert_equal ['Example', 'Example', false], app.invoke('prepare', { 'address' => 'Example' })
	end
end
