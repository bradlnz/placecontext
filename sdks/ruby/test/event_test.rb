require 'minitest/autorun'
require 'placecontext'

class PlaceContextEventTest < Minitest::Test
	def test_full_input_is_a_detached_snapshot_with_shallow_defaults
		defaults = { region: 'AU', nullable: 'default', nested: { 'discarded' => true } }
		payload = { 'nullable' => nil, 'nested' => { 'sites' => [{ 'name' => 'Example' }] }, 'event' => 'ordinary' }
		app = PlaceContext::App.new('reports')
		app.job('prepare', defaults: defaults) do |event:|
			assert_instance_of PlaceContext::PlaceContextEvent, event
			copy = event.data
			copy['nested']['sites'][0]['name'].replace('Changed')
			copy.delete('nullable')
			event.data
		end

		assert_equal payload.merge('region' => 'AU'), app.invoke('prepare', payload)
		assert_equal 'Example', payload['nested']['sites'][0]['name']
		job = app.manifest.fetch(:jobs).first
		assert_empty job.fetch(:parameters)
		refute job.fetch(:defaults).key?(:event)
	end

	def test_event_field_in_defaults_does_not_replace_event_object
		app = PlaceContext::App.new('reports')
		app.job('prepare', defaults: { event: 'default data' }) do |event:|
			assert_instance_of PlaceContext::PlaceContextEvent, event
			event.data
		end

		assert_equal({ 'event' => 'default data' }, app.invoke('prepare', {}))
		assert_equal({ 'event' => nil }, app.invoke('prepare', { 'event' => nil }))
	end

	def test_empty_object_without_schema
		app = PlaceContext::App.new('reports')
		app.job('prepare') { |event:| event.data }
		assert_equal({}, app.invoke('prepare', {}))
	end

	def test_explicit_legacy_parameter_keeps_named_value
		app = PlaceContext::App.new('reports')
		app.job('prepare', parameters: [{ name: 'event' }]) { |event:| event }
		assert_equal 'legacy', app.invoke('prepare', { 'event' => 'legacy' })
		assert_equal [{ name: 'event' }], app.manifest.fetch(:jobs).first.fetch(:parameters)
		assert_raises(ArgumentError) { app.invoke('prepare', {}) }
	end

	def test_optional_injection_preserves_conventional_keyword_binding
		app = PlaceContext::App.new('reports')
		app.job('prepare', parameters: [{ name: 'address' }]) do |address:, event: nil, cancellation:|
			[address, event.data.fetch('address'), cancellation.cancelled?]
		end
		assert_equal ['Example', 'Example', false], app.invoke('prepare', { 'address' => 'Example' })
	end
end
