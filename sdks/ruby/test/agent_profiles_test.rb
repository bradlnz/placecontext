require 'minitest/autorun'
require 'placecontext'

class AgentProfilesTest < Minitest::Test
	def test_agent_profiles_and_steps_use_v7_and_stable_keys
		app = PlaceContext::App.new('reports')
		app.agent_profile('reviewer', children: ['worker'], instructions: 'Review findings')
		app.agent_profile('worker', parent: 'reviewer')
		task = app.agent_task('work', instructions: 'Do work', response_field: 'result',
			connection_id: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', model: 'test', step_key: 'work', agent_key: 'worker')
		workflow = Class.new
		workflow.const_set(:Work, task)
		app.workflow('reports', workflow)
		manifest = app.manifest
		assert_equal 7, manifest[:version]
		child = manifest[:agents].find { |agent| agent[:key] == 'worker' }
		assert_equal 'reviewer', child[:parentKey]
		assert_equal 'none', child[:workflowAccess]
		assert_empty child[:mcpConnectionIds]
		assert_equal 'worker', manifest[:workflows][0][:steps][0][:agentKey]
		assert_equal 1, PlaceContext::App.new('old').manifest[:version]
	end

	def test_v7_preserves_queue_and_mcp_binding_with_code_agent_key
		app = PlaceContext::App.new('reports')
		id = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'
		app.agent_profile('worker', mcp_connection_ids: [id])
		task = app.agent_task('work', instructions: 'Do work', response_field: 'result',
			connection_id: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', model: 'test', step_key: 'work', agent_key: 'worker',
			mcp: { connection_id: id, tools: ['lookup'] })
		workflow = Class.new
		workflow.const_set(:Work, task)
		app.workflow('reports', workflow)
		app.queue('intake', workflow: 'reports')
		manifest = app.manifest
		assert_equal 7, manifest[:version]
		assert_equal 'intake', manifest[:queues].first[:key]
		assert_equal [id], manifest[:agents].first[:mcpConnectionIds]
		assert_equal({ connectionId: id, tools: ['lookup'] }, manifest[:workflows].first[:steps].first[:mcp])
	end

	def test_rejects_cycles_and_undeclared_parent_relationships
		app = PlaceContext::App.new('reports')
		app.agent_profile('loop', parent: 'loop')
		assert_raises(ArgumentError) { app.manifest }
		app = PlaceContext::App.new('reports')
		app.agent_profile('child', parent: 'other-package')
		assert_raises(ArgumentError) { app.manifest }
	end
end
