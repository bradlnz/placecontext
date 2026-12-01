require 'minitest/autorun'
require 'placecontext'

class QueueDefinitionTest < Minitest::Test
	def app_with_workflow
		app = PlaceContext::App.new('examples')
		step = app.job('resolve', step_key: 'resolve') { {} }
		workflow = Class.new
		workflow.const_set(:Resolve, step)
		app.workflow('feasibility', workflow)
		app
	end

	def test_queues_use_v5_and_the_existing_queue_policy_fields
		app = app_with_workflow
		app.queue('feasibility-intake', workflow: 'feasibility', name: 'Feasibility intake',
			message_ttl_seconds: 1800, receipt_retention_days: 90, max_attempts: 1, delivery_delay_seconds: 120)
		manifest = app.manifest
		assert_equal 5, manifest[:version]
		assert_equal ['feasibility'], manifest[:workflows].map { |workflow| workflow.fetch(:key) }
		assert_equal [{ key: 'feasibility-intake', workflow: 'feasibility', name: 'Feasibility intake',
			enabled: false, messageTtlSeconds: 1800, receiptRetentionDays: 90,
			maxAttempts: 1, retryDelaySeconds: 3, deliveryDelaySeconds: 120 }], manifest[:queues]
	end

	def test_queue_manifests_keep_version_three_and_four_workflow_features
		app = PlaceContext::App.new('examples')
		timed = app.human('review', instructions: 'Approve?', response_field: 'approved', step_key: 'review',
			next_step: 'complete', response_timeout_seconds: 300, on_timeout_step: 'complete')
		delayed = app.job('complete', step_key: 'complete', delay_seconds: 120) { {} }
		workflow = Class.new
		workflow.const_set(:Review, timed)
		workflow.const_set(:Complete, delayed)
		app.workflow('feasibility', workflow)
		assert_equal 4, app.manifest[:version]
		app.queue('intake', workflow: 'feasibility')
		manifest = app.manifest
		assert_equal 5, manifest[:version]
		workflow = manifest[:workflows].first
		assert_equal 300, workflow[:steps][0][:responseTimeoutSeconds]
		assert_equal 'complete', workflow[:steps][0][:onTimeoutStep]
		assert_equal 120, workflow[:steps][1][:delaySeconds]
	end

	def test_existing_manifests_keep_their_version_and_shape
		assert_equal 1, PlaceContext::App.new('empty').manifest[:version]
		manifest = app_with_workflow.manifest
		assert_equal 2, manifest[:version]
		refute manifest.key?(:queues)
	end

	def test_duplicate_keys_missing_targets_and_invalid_keys_are_rejected
		app = app_with_workflow
		app.queue(:primary, workflow: 'other')
		assert_raises(ArgumentError) { app.queue('primary', workflow: :feasibility) }
		assert_raises(ArgumentError) { app.queue('invalid/', workflow: :feasibility) }
		assert_raises(ArgumentError) { app.manifest }
	end

	def test_queue_policy_checks_integer_bounds_and_types
		app = app_with_workflow
		{
			message_ttl_seconds: 1..604_800, receipt_retention_days: 1..365, max_attempts: 1..10,
			retry_delay_seconds: 1..86_400, delivery_delay_seconds: 0..604_800
		}.each do |setting, limits|
			[limits.begin - 1, limits.end + 1, limits.begin.to_f, limits.begin.to_s, true, nil].each do |value|
				error = assert_raises(ArgumentError) { app.queue('intake', workflow: :feasibility, **{ setting => value }) }
				assert_includes error.message, setting.to_s
			end
		end
		[0, 1, 'true', nil].each do |value|
			assert_raises(ArgumentError) { app.queue('intake', workflow: :feasibility, enabled: value) }
		end
		app.queue('intake', workflow: :feasibility, enabled: true, message_ttl_seconds: 604_800,
			receipt_retention_days: 365, max_attempts: 10, retry_delay_seconds: 86_400, delivery_delay_seconds: 604_800)
		app.queue('minimum', workflow: :feasibility, message_ttl_seconds: 1, receipt_retention_days: 1,
			max_attempts: 1, retry_delay_seconds: 1, delivery_delay_seconds: 0)
		intake, minimum = app.manifest.fetch(:queues)
		assert_equal true, intake[:enabled]
		assert_equal 604_800, intake[:deliveryDelaySeconds]
		assert_equal false, minimum[:enabled]
		assert_equal 0, minimum[:deliveryDelaySeconds]
	end

	def test_queue_names_are_trimmed_unique_and_bounded_in_utf16_units
		app = app_with_workflow
		app.queue('intake', workflow: :feasibility, name: " \tIntake\u00a0")
		assert_equal 'Intake', app.manifest.fetch(:queues).first[:name]
		assert_raises(ArgumentError) { app.queue('another', workflow: :feasibility, name: 'intake') }
		[nil, :queue, " \t", 'a' * 121, "😀" * 61, "\xff"].each do |name|
			assert_raises(ArgumentError) { app.queue('another', workflow: :feasibility, name: name) }
		end
		name = "😀" * 60
		app.queue('another', workflow: :feasibility, name: name)
		assert_equal name, app.manifest.fetch(:queues).last[:name]
	end

	def test_queue_count_and_forward_declared_workflow
		app = PlaceContext::App.new('examples')
		100.times { |i| app.queue("intake-#{i}", workflow: :feasibility) }
		assert_raises(ArgumentError) { app.queue('overflow', workflow: :feasibility) }
		assert_raises(ArgumentError) { app.manifest }

		step = app.job('resolve', step_key: 'resolve') { {} }
		workflow = Class.new
		workflow.const_set(:Resolve, step)
		app.workflow('feasibility', workflow)
		assert_equal 100, app.manifest.fetch(:queues).length
	end
end
