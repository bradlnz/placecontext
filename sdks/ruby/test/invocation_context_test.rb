require 'minitest/autorun'
require 'socket'
require 'timeout'
require 'placecontext'

class InvocationContextTest < Minitest::Test
	PROJECT = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'
	WORK = { 'id' => 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb', 'lease' => 'lease-test',
		'function' => 'prepare', 'input' => { 'address' => 'Example' } }.freeze
	RESULT = { 'columns' => ['zone'], 'rows' => [['R2'], [nil]], 'truncated' => false }.freeze

	def test_worker_passes_bound_context_and_revokes_it_after_completion
		context = nil
		with_worker(lambda { |address:, invocation_context:|
			context = invocation_context
			context.query_data('site-address', address: address)
		}) do |requests|
			claim = requests.find { |path, _, _| path == 'sdk/claim' }
			assert_equal({ 'package' => 'reports' }, claim[2])
			query = requests.find { |path, _, _| path == 'sdk/data/query' }
			assert_equal ['sdk/data/query', 'Bearer test-only',
				{ 'id' => WORK['id'], 'lease' => WORK['lease'], 'queryName' => 'site-address',
					'parameters' => { 'address' => 'Example' } }], query
			assert_equal RESULT, requests.find { |path, _, _| path == 'sdk/complete' }[2]['output']
			assert_match(/no longer active/, assert_raises(RuntimeError) { context.query_data('site-address') }.message)
		end
	end

	def test_worker_combines_full_input_and_query_context
		handler = lambda do |address:, function_input:, invocation_context:, cancellation:|
			assert_equal address, function_input.data.fetch('address')
			refute cancellation.cancelled?
			invocation_context.query_data('site-address', address: function_input.data.fetch('address'))
		end
		with_worker(handler) do |requests|
			assert_equal RESULT, requests.find { |path, _, _| path == 'sdk/complete' }[2]['output']
		end
	end

	def test_worker_sanitizes_denial
		handler = lambda do |address:, invocation_context:|
			invocation_context.query_data('site-address', address: address)
		rescue PlaceContext::DataQueryError => error
			assert_equal 403, error.status
			assert_nil error.cause
			raise
		end
		with_worker(handler, query_status: 403) do |requests|
			body = requests.find { |path, _, _| path == 'sdk/complete' }[2]
			assert_equal 'The saved query was unavailable for this SDK invocation', body['error']
			refute body.key?('output')
		end
	end

	def test_heartbeat_cancellation_interrupts_in_flight_query_without_completion
		cancelled = false
		handler = lambda do |address:, invocation_context:|
			invocation_context.query_data('site-address', address: address)
		rescue RuntimeError => error
			cancelled = error.message == 'SDK invocation cancelled'
			raise
		end
		with_worker(handler, cancel: true) do |requests|
			assert cancelled
			assert_includes requests.map(&:first), 'sdk/data/query'
			assert_includes requests.map(&:first), 'sdk/heartbeat'
			refute_includes requests.map(&:first), 'sdk/complete'
		end
	end

	def test_local_invocation_and_manifest_do_not_accept_an_injected_context
		app = PlaceContext::App.new('reports')
		app.job('prepare', parameters: [{ name: 'address' }]) { |address:, invocation_context:| address }
		invocation = assert_raises(RuntimeError) { app.invoke('prepare', { 'address' => 'x', 'invocation_context' => 'spoofed' }) }
		assert_match(/active worker/, invocation.message)
		definition = app.manifest.fetch(:jobs).first
		assert_equal [{ name: 'address' }], definition[:parameters]
		assert_empty definition[:defaults]
		assert_raises(ArgumentError) { app.job('bad', defaults: { invocation_context: true }) {} }
		assert_raises(ArgumentError) { app.job('bad', parameters: [{ name: 'invocation_context' }]) {} }
	end

	private

	def with_worker(handler, query_status: 200, cancel: false)
		server = TCPServer.new('127.0.0.1', 0)
		requests = Queue.new
		connections = []
		receiver = Thread.new do
			loop do
				socket = server.accept
				connections << Thread.new(socket) do |io|
					begin
						line = io.gets
						path = line.split[1].delete_prefix("/api/v1/projects/#{PROJECT}/").split('?').first
						headers = {}
						while (header = io.gets) && header != "\r\n"
							key, value = header.split(':', 2)
							headers[key.downcase] = value.strip
						end
						body = JSON.parse(io.read(headers.fetch('content-length').to_i))
						requests << [path, headers['authorization'], body]
						status, payload = case path
						when 'sdk/claim' then [200, { 'work' => WORK }]
						when 'sdk/data/query'
							# Keep the response open until cancellation closes its connection.
							if cancel
								io.read
								next
							end
							[query_status, query_status == 200 ? RESULT : { 'error' => 'sensitive denied detail' }]
						when 'sdk/heartbeat' then [cancel ? 409 : 200, {}]
						else [200, {}]
						end
						payload = JSON.generate(payload)
						io.write("HTTP/1.1 #{status} Result\r\nContent-Type: application/json\r\nContent-Length: #{payload.bytesize}\r\nConnection: close\r\n\r\n#{payload}")
					ensure
						io.close
					end
				end
			end
		end
		app = PlaceContext::App.new('reports')
		app.job('prepare', handler, parameters: [{ name: 'address' }])
		Timeout.timeout(7) { app.serve("http://127.0.0.1:#{server.addr[1]}", PROJECT, 'test-only', once: true) }
		yield Array.new(requests.size) { requests.pop }
	ensure
		receiver&.kill&.join
		connections&.each { |thread| thread.kill.join }
		server&.close
	end
end
