require 'minitest/autorun'
require 'placecontext'

class QueueClientTest < Minitest::Test
	QUEUE = '11111111-1111-1111-1111-111111111111'
	TRACKING = '22222222-2222-2222-2222-222222222222'
	FIRST_RUN = '33333333-3333-3333-3333-333333333333'
	RETRY_RUN = '44444444-4444-4444-4444-444444444444'
	PATH = "/tenant/api/v1/queues/#{QUEUE}/messages"
	TOKEN = 'pct_test'
	RECEIPT = { 'trackingId' => TRACKING, 'chainRunId' => FIRST_RUN, 'status' => 'Queued',
		'availableAt' => '2026-12-02T02:00:00Z', 'expiresAt' => '2026-12-03T02:00:00Z',
		'previousRunIds' => [] }.freeze

	def setup
		@queue = PlaceContext::QueueClient.new(endpoint: 'https://placecontext.example:8443/tenant/',
			token: TOKEN, queue_id: QUEUE)
	end

	def test_submit_uses_queue_contract_and_keeps_the_durable_receipt
		mock_request('202', JSON.generate(RECEIPT), check: ->(request) {
			assert_equal 'POST', request.method
			assert_equal PATH, request.path
			assert_equal 'application/json', request['Content-Type']
			assert_equal 'ossen-report:42', request['Idempotency-Key']
			assert_equal '2026-12-02T12:00:00.125+10:00', request['X-Execute-At']
			assert_equal({ 'report' => { 'id' => '42' } }, JSON.parse(request.body))
		}) do
			time = Time.iso8601('2026-12-02T12:00:00.125+10:00')
			assert_equal RECEIPT, @queue.submit({ report: { id: '42' } }, idempotency_key: 'ossen-report:42', execute_at: time)
		end
	end

	def test_unscheduled_submission_omits_header
		mock_request('202', JSON.generate(RECEIPT), check: ->(request) {
			assert_nil request['X-Execute-At']
		}) do
			assert_equal TRACKING, @queue.submit({}, idempotency_key: 'ossen-report:42').fetch('trackingId')
		end
	end

	def test_status_keeps_the_same_tracking_id_when_the_workflow_retries
		snapshot = RECEIPT.merge('chainRunId' => RETRY_RUN, 'status' => 'RetryPending', 'previousRunIds' => [FIRST_RUN])
		mock_request('200', JSON.generate(snapshot), check: ->(request) {
			assert_equal 'GET', request.method
			assert_equal "#{PATH}/#{TRACKING}", request.path
			assert_nil request.body
			assert_nil request['Idempotency-Key']
		}) do
			assert_equal snapshot, @queue.status(TRACKING)
		end
	end

	def test_rejects_invalid_input_before_http
		reject_http = ->(*) { flunk 'Invalid input should not reach the server' }
		Net::HTTP.stub(:start, reject_http) do
			assert_raises(ArgumentError) { @queue.submit([], idempotency_key: 'x') }
			assert_raises(ArgumentError) { @queue.submit({}, idempotency_key: '') }
			assert_raises(ArgumentError) { @queue.submit({}, idempotency_key: "\r\nX-Unexpected: header") }
			assert_raises(ArgumentError) { @queue.submit({}, idempotency_key: 'x' * 129) }
			assert_raises(ArgumentError) { @queue.submit({}, idempotency_key: 'x', execute_at: '2026-12-02') }
			assert_raises(ArgumentError) { @queue.status('../other') }
			assert_raises(ArgumentError) do
				PlaceContext::QueueClient.new(endpoint: 'https://user:secret@placecontext.example', token: TOKEN, queue_id: QUEUE)
			end
			assert_raises(ArgumentError) do
				PlaceContext::QueueClient.new(endpoint: 'https://placecontext.example', token: 'owner-api-key', queue_id: QUEUE)
			end
		end
	end

	def test_raises_request_error_without_including_the_response_body
		%w[302 401 403 404 409].each do |code|
			mock_request(code, 'sensitive input that should not reach application logs') do
				error = assert_raises(PlaceContext::RequestError) { @queue.submit({}, idempotency_key: 'x') }
				assert_equal code.to_i, error.status
				assert_equal "PlaceContext request failed (#{code})", error.message
			end
		end
		refute_includes @queue.inspect, TOKEN
	end

	def test_rejects_malformed_and_mismatched_receipts
		['not JSON', '{}', JSON.generate(RECEIPT.merge('trackingId' => RETRY_RUN))].each do |body|
			mock_request('200', body) { assert_raises(IOError) { @queue.status(TRACKING) } }
		end
	end

	private

	def mock_request(code, body, check: ->(_request) {})
		client = Object.new
		test_case = self
		client.define_singleton_method(:request) do |request|
			test_case.assert_equal "Bearer #{TOKEN}", request['Authorization']
			test_case.assert_equal 'application/json', request['Accept']
			check.call(request)
			Struct.new(:code, :body).new(code, body)
		end
		start = lambda do |host, port, use_ssl:, open_timeout:, read_timeout:, &block|
			assert_equal 'placecontext.example', host
			assert_equal 8443, port
			assert use_ssl
			assert_operator open_timeout, :>, 0
			assert_operator read_timeout, :>, 0
			block.call(client)
		end
		Net::HTTP.stub(:start, start) { yield }
	end
end
