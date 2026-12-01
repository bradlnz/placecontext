require 'time'

module PlaceContext
	class QueueClient
		GUID = /\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z/i
		private_constant :GUID

		def initialize(endpoint:, token:, queue_id:)
			base = URI(endpoint)
			unless %w[http https].include?(base.scheme) && base.host && !base.host.empty? &&
				!base.userinfo && !base.query && !base.fragment
				raise ArgumentError, 'Provide an HTTP(S) endpoint without credentials, query, or fragment'
			end
			unless token.is_a?(String) && /\Apct_[[:graph:]]+\z/.match?(token)
				raise ArgumentError, 'Provide a PlaceContext personal API token (pct_)'
			end
			validate_id(queue_id, 'queue')
			@messages = "#{base.to_s.sub(%r{/+\z}, '')}/api/v1/queues/#{queue_id}/messages"
			@token = token.dup.freeze
		rescue URI::InvalidURIError
			raise ArgumentError, 'Provide a valid HTTP(S) endpoint', cause: nil
		end

		def submit(payload, idempotency_key:, execute_at: nil)
			raise ArgumentError, 'Queue input must be a JSON object' unless payload.is_a?(Hash)
			unless idempotency_key.is_a?(String) && !idempotency_key.empty? && idempotency_key == idempotency_key.strip &&
				idempotency_key.encode(Encoding::UTF_16LE).bytesize <= 256 && !/[[:cntrl:]]/.match?(idempotency_key)
				raise ArgumentError, 'Provide a stable idempotency key of 1–128 characters, without surrounding whitespace'
			end
			raise ArgumentError, 'Scheduled execution requires a Time value' unless execute_at.nil? || execute_at.is_a?(Time)

			request = Net::HTTP::Post.new(URI(@messages))
			request['Content-Type'] = 'application/json'
			request['Idempotency-Key'] = idempotency_key
			request['X-Execute-At'] = execute_at.iso8601(3) if execute_at
			request.body = JSON.generate(payload)
			send_request(request, '202')
		end

		def status(tracking_id)
			validate_id(tracking_id, 'tracking')
			path = "#{@messages}/#{tracking_id}"
			receipt = send_request(Net::HTTP::Get.new(URI(path)), '200')
			unless receipt.fetch('trackingId').casecmp?(tracking_id)
				raise IOError, 'PlaceContext returned a different queue receipt'
			end
			receipt
		end

		def inspect
			"#<#{self.class}>"
		end

		private

		def validate_id(value, name)
			unless valid_id?(value)
				raise ArgumentError, "Provide a valid #{name} ID"
			end
		end

		def valid_id?(value)
			value.is_a?(String) && GUID.match?(value) && value != '00000000-0000-0000-0000-000000000000'
		end

		def send_request(request, expected_status)
			uri = request.uri
			request['Authorization'] = "Bearer #{@token}"
			request['Accept'] = 'application/json'
			response = Net::HTTP.start(uri.host, uri.port, use_ssl: uri.scheme == 'https', open_timeout: 10, read_timeout: 60) do |http|
				http.request(request)
			end
			raise RequestError.new(response, include_body: false) unless response.code == expected_status

			receipt = JSON.parse(response.body.to_s)
			unless receipt.is_a?(Hash) && valid_id?(receipt['trackingId']) &&
				valid_id?(receipt['chainRunId']) && receipt['status'].is_a?(String) && !receipt['status'].empty?
				raise IOError, 'PlaceContext returned an invalid queue receipt'
			end
			receipt
		rescue JSON::ParserError
			raise IOError, 'PlaceContext returned invalid queue receipt JSON', cause: nil
		end
	end
end
