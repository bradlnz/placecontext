require 'minitest/autorun'
require_relative '../lib/placecontext'

class AgentStepMcpTest < Minitest::Test
	MODEL = '507e7f9c-0b34-4ae6-91b7-a9cf1515b04e'
	AGENT = 'f5ad078d-a8df-4211-9eb3-c7457354be1e'
	SERVER = '6e9c4f23-191a-464b-84a4-0da800698e15'

	def app_with(**options)
		app = PlaceContext::App.new('feasibility')
		step = app.agent_task('lookup', instructions: 'Find report metadata', response_field: 'report',
			connection_id: MODEL, model: 'test', **options)
		workflow = Class.new
		workflow.const_set(:Lookup, step)
		app.workflow('report', workflow)
		app
	end

	def test_restricts_named_agent_task
		names = ['report_lookup']
		app = app_with(agent_id: AGENT, step_key: 'lookup', mcp: { connection_id: SERVER, tools: names })
		names << 'send_report'
		manifest = app.manifest
		assert_equal 6, manifest[:version]
		assert_equal({ connectionId: SERVER, tools: ['report_lookup'] }, manifest[:workflows][0][:steps][0][:mcp])
	end

	def test_v6_preserves_queue_definition_delay_and_response_timeout
		app = PlaceContext::App.new('feasibility')
		review = app.human('review', instructions: 'Approve?', response_field: 'approval', step_key: 'review',
			next_step: 'lookup', on_timeout_step: 'expired', response_timeout_seconds: 30)
		lookup = app.agent_task('lookup', instructions: 'Find report metadata', response_field: 'report',
			connection_id: MODEL, model: 'test', agent_id: AGENT, step_key: 'lookup', delay_seconds: 45,
			mcp: { connection_id: SERVER, tools: ['report_lookup'] })
		expired = app.job('expired', step_key: 'expired') { {} }
		workflow = Class.new
		workflow.const_set(:Review, review)
		workflow.const_set(:Lookup, lookup)
		workflow.const_set(:Expired, expired)
		app.workflow('report', workflow)
		app.queue('intake', workflow: 'report')
		manifest = app.manifest
		assert_equal 6, manifest[:version]
		assert_equal 'intake', manifest[:queues].first[:key]
		steps = manifest[:workflows].first[:steps].to_h { |step| [step[:key], step] }
		assert_equal 30, steps['review'][:responseTimeoutSeconds]
		assert_equal 'expired', steps['review'][:onTimeoutStep]
		assert_equal 45, steps['lookup'][:delaySeconds]
		assert_equal ['report_lookup'], steps['lookup'][:mcp][:tools]
	end

	def test_legacy_version_and_invalid_restrictions
		assert_equal 2, app_with(agent_id: AGENT, step_key: 'lookup').manifest[:version]
		assert_raises(ArgumentError) { app_with(step_key: 'lookup', mcp: { connection_id: SERVER, tools: ['report_lookup'] }) }
		assert_raises(ArgumentError) { app_with(agent_id: AGENT, order: 1, mcp: { connection_id: SERVER, tools: ['report_lookup'] }) }
		[[], ['*'], ['report_lookup', 'report_lookup']].each do |tools|
			assert_raises(ArgumentError) { app_with(agent_id: AGENT, step_key: 'lookup', mcp: { connection_id: SERVER, tools: tools }) }
		end
	end
end
