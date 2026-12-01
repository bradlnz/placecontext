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
end
