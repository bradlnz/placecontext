require 'minitest/autorun'
require 'placecontext'

class SubWorkflowTest < Minitest::Test
	def declare_workflow(app, key, **steps)
		workflow = Class.new
		steps.each { |constant, step| workflow.const_set(constant, step) }
		app.workflow(key, workflow)
	end

	def test_emits_v8_for_a_child_declared_after_parent_and_retains_agent_and_queue
		app = PlaceContext::App.new('orders')
		run_child = app.sub_workflow('run-review', child_workflow: 'review-order', step_key: 'review', next_step: 'approve')
		approve = app.human('approve-order', step_key: 'approve', instructions: 'Approve?', response_field: 'approved')
		declare_workflow(app, 'orders', Review: run_child, Approve: approve)
		score = app.job('score-order', step_key: 'score') { {} }
		declare_workflow(app, 'review-order', Score: score)
		app.queue('inbox', workflow: 'orders')
		app.agent_profile('reviewer')

		manifest = app.manifest
		assert_equal 8, manifest[:version]
		assert_equal 'orders', manifest[:queues][0][:workflow]
		assert_equal 'reviewer', manifest[:agents][0][:key]
		assert_equal({ type: 'subWorkflow', childWorkflow: 'review-order', key: 'review', nextStep: 'approve', when: nil },
			manifest[:workflows][0][:steps][0])
		assert_equal ['score-order'], manifest[:jobs].map { |job| job[:key] }
	end

	def test_requires_a_valid_same_package_child_and_named_placement
		app = PlaceContext::App.new('orders')
		assert_raises(ArgumentError) { app.sub_workflow('broken', child_workflow: 'elsewhere/child', step_key: 'run') }
		assert_raises(ArgumentError) { app.sub_workflow('broken', child_workflow: 'missing', step_key: nil) }
		step = app.sub_workflow('run-review', child_workflow: 'missing', step_key: 'review')
		declare_workflow(app, 'orders', Review: step)
		assert_match(/declared in this package/, assert_raises(ArgumentError) { app.manifest }.message)
	end
end
