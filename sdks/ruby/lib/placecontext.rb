require 'ipaddr'
require 'json'
require 'net/http'
require 'uri'

module PlaceContext
  Config = Struct.new(:endpoint, :project_id, :api_key, keyword_init: true) do
    def initialize(endpoint:, project_id:, api_key:)
      base = URI(endpoint)
      unless %w[http https].include?(base.scheme) && base.host && !base.userinfo && !base.query && !base.fragment &&
          /\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z/i.match?(project_id) &&
          project_id != '00000000-0000-0000-0000-000000000000' && !api_key.to_s.empty?
        raise ArgumentError, 'SDK configuration requires an HTTP(S) endpoint, project ID and API key'
      end
      super
      freeze
    end
  end

  class RequestError < StandardError
    attr_reader :status
    def initialize(response, include_body: true)
      @status = response.code.to_i
      message = "PlaceContext request failed (#{response.code})"
      super(include_body ? "#{message}: #{response.body}" : message)
    end
  end

  class CancellationToken
    def initialize
      @mutex, @wake, @cancelled = Mutex.new, ConditionVariable.new, false
    end
    def cancel
      @mutex.synchronize { @cancelled = true; @wake.broadcast }
    end
    def cancelled?
      @mutex.synchronize { @cancelled }
    end
    def check!
      raise 'SDK invocation cancelled' if cancelled?
    end
    def wait(seconds)
      deadline = Process.clock_gettime(Process::CLOCK_MONOTONIC) + seconds
      @mutex.synchronize do
        until @cancelled
          remaining = deadline - Process.clock_gettime(Process::CLOCK_MONOTONIC)
          break if remaining <= 0
          @wake.wait(@mutex, remaining)
        end
      end
      check!
    end
  end

	class DataQueryError < StandardError
		attr_reader :status

		def initialize(status = nil)
			@status = status
			super('The saved query was unavailable for this SDK invocation')
		end
	end

	class InvocationContext
		def initialize(cancellation, &query)
			@cancellation, @query = cancellation, query
			@mutex, @active = Mutex.new, true
		end

		# Read a server-approved saved query from this active job's project.
		def query_data(name, parameters = nil)
			raise ArgumentError, 'Provide a saved query name' unless name.is_a?(String) && !name.strip.empty?
			if !parameters.nil? && (!parameters.is_a?(Hash) || parameters.any? { |key, value|
				(!key.is_a?(String) && !key.is_a?(Symbol)) || !scalar?(value)
			})
				raise ArgumentError, 'Saved query parameters must be an object of scalar values'
			end
			check_active!
			request = Thread.new do
				Thread.current.report_on_exception = false
				check_active!
				@query.call(name, parameters)
			end
			begin
				until request.join(0.05)
					check_active!
				end
				check_active!
				request.value
			ensure
				request.kill.join if request.alive?
			end
		end

		# Internal lifecycle hook; ending the handler invalidates retained contexts.
		def complete
			@mutex.synchronize { @active = false }
		end

		private

		def check_active!
			raise 'The SDK invocation is no longer active' unless @mutex.synchronize { @active }
			@cancellation.check!
		end

		def scalar?(value)
			value.nil? || value.equal?(true) || value.equal?(false) || value.is_a?(String) ||
				value.is_a?(Integer) || (value.is_a?(Float) && value.finite?)
		end
	end

	# Snapshot of the complete effective JSON input for one function invocation.
	class PlaceContextEvent
		def initialize(values)
			@json = JSON.generate(values).freeze
		end

		# Each read returns a detached copy, including nested arrays and objects.
		def data
			JSON.parse(@json)
		end
	end

  class App
    def initialize(package, config: nil)
      @package = package
      @config = config
      @placements = []
      @jobs, @workflows, @steps, @agents = {}, {}, {}, {}
    end

		# A project profile declaration; distinct from agent(), which declares a workflow step.
		def agent_profile(key, name: key.to_s, instructions: '', parent: nil, children: [],
			model_connection_id: nil, model: nil, workflow_access: 'none', table_access: 'none',
			source_access: 'none', artifact_access: 'none', workflow_keys: [], mcp_connection_ids: [], source_capabilities: [])
			key = key.to_s
			raise ArgumentError, "Duplicate agent profile: #{key}" if @agents.key?(key)
			@agents[key] = [{ key: key, name: name, instructions: instructions, modelConnectionId: model_connection_id,
				model: model, workflowAccess: workflow_access, tableAccess: table_access, sourceAccess: source_access,
				artifactAccess: artifact_access, workflowKeys: workflow_keys.map(&:to_s),
				mcpConnectionIds: mcp_connection_ids.dup, sourceCapabilities: source_capabilities.dup },
				parent&.to_s, children.map(&:to_s)]
		end

    def register(key, step)
      key = key.to_s
      raise ArgumentError, "Duplicate declaration: #{key}" if @steps.key?(key)
      @steps[key] = step
      step
    end

    def job(key, callable = nil, name: key.to_s, description: nil, parameters: [], defaults: {}, order: nil, when_condition: nil, step_key: nil, next_step: nil, else_step: nil, delay_seconds: nil, response_timeout_seconds: nil, on_timeout_step: nil, &block)
      callable ||= block
      raise ArgumentError, 'Job needs a callable' unless callable.respond_to?(:call)
      if parameters.any? { |parameter| parameter.fetch(:name).to_s == 'invocation_context' } ||
          defaults.keys.any? { |name| name.to_s == 'invocation_context' }
        raise ArgumentError, 'invocation_context is reserved for the active worker'
      end
      step = register(key, { type: 'job', job: key.to_s })
      place(key, order, when_condition, step_key: step_key, next_step: next_step, else_step: else_step, delay_seconds: delay_seconds, response_timeout_seconds: response_timeout_seconds, on_timeout_step: on_timeout_step)
      @jobs[key.to_s] = [callable, { key: key.to_s, name: name, description: description, parameters: parameters,
        defaults: defaults }]
      step
    end

    def human(key, instructions:, response_field:, response_type: 'text', order: nil, when_condition: nil, step_key: nil, next_step: nil, else_step: nil, delay_seconds: nil, response_timeout_seconds: nil, on_timeout_step: nil)
      place(key, order, when_condition, step_key: step_key, next_step: next_step, else_step: else_step, delay_seconds: delay_seconds, response_timeout_seconds: response_timeout_seconds, on_timeout_step: on_timeout_step)
      register(key, { type: 'humanInput', instructions: instructions, responseField: response_field,
        responseType: response_type, agentProvider: 'external' })
    end

    def agent(key, instructions:, response_field:, provider: 'automatic', connection_id: nil, model: nil, agent_id: nil, order: nil, when_condition: nil, step_key: nil, next_step: nil, else_step: nil, delay_seconds: nil, response_timeout_seconds: nil, on_timeout_step: nil, agent_key: nil)
      place(key, order, when_condition, step_key: step_key, next_step: next_step, else_step: else_step, delay_seconds: delay_seconds, response_timeout_seconds: response_timeout_seconds, on_timeout_step: on_timeout_step)
      definition = { type: 'agentInput', instructions: instructions, responseField: response_field,
        agentProvider: provider, connectionId: connection_id, model: model, agentId: agent_id }
		definition[:agentKey] = agent_key.to_s unless agent_key.nil?
      register(key, definition)
    end

    def agent_task(key, instructions:, response_field:, connection_id:, model:, agent_id: nil, order: nil, when_condition: nil, step_key: nil, next_step: nil, else_step: nil, delay_seconds: nil, response_timeout_seconds: nil, on_timeout_step: nil, mcp: nil, agent_key: nil)
		definition = { type: 'agentTask', instructions: instructions, responseField: response_field,
			agentProvider: 'automatic', connectionId: connection_id, model: model, agentId: agent_id }
		unless mcp.nil?
			unless step_key && (agent_key || (agent_id.is_a?(String) && !agent_id.empty?))
				raise ArgumentError, 'MCP restrictions require a named agent task with a configured agent'
			end
			mcp_id = mcp[:connection_id] if mcp.is_a?(Hash)
			tools = mcp[:tools] if mcp.is_a?(Hash)
			unless mcp.is_a?(Hash) && mcp.size == 2 &&
				mcp_id.is_a?(String) && mcp_id.match?(/\A[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\z/i) &&
				mcp_id != '00000000-0000-0000-0000-000000000000' &&
				tools.is_a?(Array) && tools.size.between?(1, 32) && tools.uniq.size == tools.size &&
				tools.all? { |tool| tool.is_a?(String) && tool.match?(/\A[A-Za-z0-9_.-]{1,200}\z/) }
				raise ArgumentError, 'Provide a configured MCP connection ID and 1–32 distinct literal tool names'
			end
			definition[:mcp] = { connectionId: mcp_id.dup.freeze, tools: tools.map { |tool| tool.dup.freeze }.freeze }.freeze
		end
		place(key, order, when_condition, step_key: step_key, next_step: next_step, else_step: else_step, delay_seconds: delay_seconds, response_timeout_seconds: response_timeout_seconds, on_timeout_step: on_timeout_step)
		definition[:agentKey] = agent_key.to_s unless agent_key.nil?
		register(key, definition)
    end

		def sub_workflow(key, child_workflow:, step_key:, next_step: nil, when_condition: nil, else_step: nil, delay_seconds: nil)
			child_key = child_workflow.to_s
			key_format = /\A[a-zA-Z][a-zA-Z0-9_.-]{0,119}\z/
			unless key_format.match?(child_key)
				raise ArgumentError, 'Provide a child workflow key declared in this package'
			end
			unless step_key.is_a?(String) && key_format.match?(step_key)
				raise ArgumentError, 'Nested workflows require a named step'
			end
			step = register(key, { type: 'subWorkflow', childWorkflow: child_key })
			place(key, nil, when_condition, step_key: step_key, next_step: next_step, else_step: else_step, delay_seconds: delay_seconds)
			step
		end

    def place(key, order, condition, step_key: nil, next_step: nil, else_step: nil, delay_seconds: nil, response_timeout_seconds: nil, on_timeout_step: nil)
      if step_key.nil? && (!next_step.nil? || !else_step.nil?)
        raise ArgumentError, 'Routing requires step_key'
      end
      @placements << [key.to_s, nil, order, condition, step_key, next_step, else_step, delay_seconds, response_timeout_seconds, on_timeout_step] unless [order, step_key, delay_seconds, response_timeout_seconds, on_timeout_step].all?(&:nil?)
    end

    def named_workflow_steps(placements)
      by_key = {}
      placements.each do |placement|
        _, _, order, condition, key, _, else_step = placement
        unless order.nil? && key.is_a?(String) && /\A[a-zA-Z][a-zA-Z0-9_.-]{0,119}\z/.match?(key) && !by_key.key?(key)
          raise ArgumentError, 'Named workflows require every step to have a unique key and no numeric order'
        end
        raise ArgumentError, 'else_step requires when_condition' if !else_step.nil? && condition.to_s.strip.empty?
        by_key[key] = placement
      end
      incoming = by_key.keys.to_h { |key| [key, 0] }
      successors = ->(p) { [*p[5..6], p[9]].compact.reject { |target| target == '$end' }.uniq }
      placements.each do |placement|
        successors.call(placement).each do |target|
          raise ArgumentError, "Unknown next step: #{target}" unless incoming.key?(target)
          incoming[target] += 1
        end
      end
      ready = incoming.select { |_, count| count.zero? }.keys
      raise ArgumentError, 'Named workflows require one starting step' unless ready.length == 1
      ordered = []
      until ready.empty?
        placement = by_key.fetch(ready.sort!.shift)
        ordered << placement
        successors.call(placement).each do |target|
          incoming[target] -= 1
          ready << target if incoming[target].zero?
        end
      end
      raise ArgumentError, 'Named workflows cannot contain cycles' unless ordered.length == placements.length
      ordered
    end

    def workflow(key, type, name: key.to_s, description: nil)
      raise ArgumentError, 'Workflow metadata belongs to a class' unless type.is_a?(Class)
      register(key, nil)
      @workflows[key.to_s] = { key: key.to_s, name: name, description: description }
      references = type.constants(false).map { |constant| type.const_get(constant) }
      @placements.each do |placement|
        next unless references.any? { |value| value.equal?(@steps[placement[0]]) }
        raise ArgumentError, 'A step already belongs to a workflow class' if placement[1]
        placement[1] = key.to_s
      end
      type
    end

    def manifest
      raise ArgumentError, 'A step references an undeclared workflow' if @placements.any? { |p| !@workflows.key?(p[1]) }
	  @placements.each do |_, _, _, condition, step_key, _, _, delay_seconds|
		next if delay_seconds.nil?
		unless delay_seconds.is_a?(Integer) && delay_seconds.between?(1, 2_147_483_647) && !step_key.nil? && condition.nil?
		  raise ArgumentError, 'A positive delay_seconds requires a named step without when_condition'
		end
	  end
			uses_nesting = false
      workflows = @workflows.values.map do |w|
        placements = @placements.select { |p| p[1] == w[:key] }
        named = placements.any? { |p| !p[4].nil? }
        if named
          ordered = named_workflow_steps(placements)
        else
          orders = placements.map { |p| p[2] }
          if orders.empty? || orders.any? { |n| !n.is_a?(Integer) || n < 1 } || orders.uniq.length != orders.length
            raise ArgumentError, "Workflow '#{w[:key]}' requires steps with unique positive orders"
          end
          ordered = placements.sort_by { |p| p[2] }
        end
        w.merge(steps: ordered.map do |key, _, _, condition, step_key, next_step, else_step, delay_seconds, response_timeout_seconds, on_timeout_step|
          definition = @steps.fetch(key).merge(when: condition)
			if definition[:type] == 'subWorkflow'
				unless @workflows.key?(definition[:childWorkflow])
					raise ArgumentError, 'Each child workflow must be declared in this package'
				end
				uses_nesting = true
			end
			if definition.key?(:agentKey) && (!@agents.key?(definition[:agentKey]) || definition[:agentId] || definition[:agentProvider] != 'automatic')
				raise ArgumentError, 'agent_key requires an automatic step, an agent profile defined in this package and no agent_id'
			end
		  unless response_timeout_seconds.nil? && on_timeout_step.nil?
			  type = definition[:type]
			  accepts_responses = type == 'humanInput' || (type == 'agentInput' && definition[:agentProvider] == 'external')
			  unless response_timeout_seconds.is_a?(Integer) && response_timeout_seconds.between?(1, 2_147_483_647) &&
				  named && !['', '$end'].include?(on_timeout_step) && accepts_responses
				raise ArgumentError, 'A positive response timeout and optional named timeout route require a named human or external agent step'
			  end
			  definition[:responseTimeoutSeconds] = response_timeout_seconds
			  definition[:onTimeoutStep] = on_timeout_step unless on_timeout_step.nil?
		  end
          if named
            definition.merge!(key: step_key, nextStep: next_step || '$end')
            definition[:elseStep] = else_step || '$end' unless condition.to_s.strip.empty?
			definition[:delaySeconds] = delay_seconds unless delay_seconds.nil?
          end
          definition
        end)
      end
			version = 1
			version = 2 if @placements.any? { |p| !p[4].nil? }
			version = 3 if @placements.any? { |p| !p[7].nil? }
			version = 4 if @placements.any? { |p| !p[8].nil? }
			queues = @queues&.values
			version = 5 if queues && !queues.empty?
			version = 6 if workflows.any? { |workflow| workflow[:steps].any? { |step| step[:mcp] } }
			version = 7 unless @agents.empty?
			version = 8 if uses_nesting
			result = { version: version, package: @package, jobs: @jobs.values.map(&:last), workflows: workflows }
			result[:agents] = agent_manifest unless @agents.empty?
			return result if queues.nil? || queues.empty?

			unless queues.all? { |queue| @workflows.key?(queue.fetch(:workflow)) }
				raise ArgumentError, 'Each queue must target a workflow declared in this manifest'
			end
			result.merge(queues: queues)
    end

		def queue(key, workflow:, name: key.to_s, enabled: false, message_ttl_seconds: 86_400,
			receipt_retention_days: 30, max_attempts: 3, retry_delay_seconds: 3, delivery_delay_seconds: 0)
			key = key.to_s
			unless /\A[a-zA-Z][a-zA-Z0-9_.-]{0,119}\z/.match?(key)
				raise ArgumentError, 'Queue keys must start with a letter and contain letters, digits, dots, underscores or hyphens'
			end
			@queues ||= {}
			raise ArgumentError, "Duplicate queue: #{key}" if @queues.key?(key)
			raise ArgumentError, 'A package supports up to 100 queues' if @queues.length >= 100

			name = normalize_queue_name(name)
			if @queues.values.any? { |queue| queue.fetch(:name).casecmp?(name) }
				raise ArgumentError, "Duplicate queue name: #{name}"
			end
			raise ArgumentError, 'Queue enabled must be a boolean' unless enabled.equal?(true) || enabled.equal?(false)

			{
				message_ttl_seconds: [message_ttl_seconds, 1, 604_800],
				receipt_retention_days: [receipt_retention_days, 1, 365],
				max_attempts: [max_attempts, 1, 10],
				retry_delay_seconds: [retry_delay_seconds, 1, 86_400],
				delivery_delay_seconds: [delivery_delay_seconds, 0, 604_800]
			}.each do |setting, (value, minimum, maximum)|
				unless value.is_a?(Integer) && value.between?(minimum, maximum)
					raise ArgumentError, "Queue #{setting} must be an integer between #{minimum} and #{maximum}"
				end
			end

			@queues[key] = { key: key, workflow: workflow.to_s, name: name, enabled: enabled,
				messageTtlSeconds: message_ttl_seconds, receiptRetentionDays: receipt_retention_days,
				maxAttempts: max_attempts, retryDelaySeconds: retry_delay_seconds, deliveryDelaySeconds: delivery_delay_seconds }
		end

		private def normalize_queue_name(name)
			message = 'Queue name must contain 1–120 characters'
			raise ArgumentError, message unless name.is_a?(String) && name.valid_encoding?

			name = name.encode(Encoding::UTF_8).gsub(/\A[[:space:]]+|[[:space:]]+\z/, '')
			raise ArgumentError, message unless (name.encode(Encoding::UTF_16LE).bytesize / 2).between?(1, 120)

			name
		rescue EncodingError
			raise ArgumentError, message
		end

		private def agent_manifest
			parents = {}
			link = ->(child, parent) do
				raise ArgumentError, 'Agent relationships must reference profiles declared in this package' unless @agents.key?(child) && @agents.key?(parent)
				raise ArgumentError, "Conflicting parents for '#{child}'" if parents[child] && parents[child] != parent
				parents[child] = parent
			end
			@agents.each do |key, (_, parent, children)|
				link.call(key, parent) if parent
				children.each { |child| link.call(child, key) }
			end
			parents.each_key do |key|
				visited = { key => true }
				while (parent = parents[key])
					raise ArgumentError, 'Agent parent relationships cannot contain cycles' if visited[parent]
					visited[parent] = true
					key = parent
				end
			end
			@agents.map { |key, (agent, _, _)| agent.merge(parentKey: parents[key]) }
		end

    def request(path, payload)
      raise ArgumentError, 'Configure the SDK endpoint, project ID and API key first' unless @config
      post(@config.endpoint, @config.project_id, @config.api_key, path, payload)
    end

    def invoke_path(path, input)
      request('code/invoke', { package: @package, path: path, input: input })
    end

    def cancel(run)
      request('code/cancel', run)
    end

    def get_run(run)
      request('code/status', run)
    end

    def sync(url = nil, project_id = nil, api_key = nil, overwrite: false)
      @config = Config.new(endpoint: url, project_id: project_id, api_key: api_key) if url
      request("code/sync?overwrite=#{overwrite == true}", manifest)
    end

    def post(url, project_id, api_key, path, payload, include_body: true, read_timeout: 60, proxy: :ENV)
      base = URI(url)
      unless %w[http https].include?(base.scheme) && base.host && !base.userinfo && !base.query && !base.fragment
        raise ArgumentError, 'Provide an HTTP(S) server URL without credentials, query, or fragment'
      end
      unless /\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z/i.match?(project_id)
        raise ArgumentError, 'Invalid project ID'
      end
      uri = URI("#{url.sub(%r{/$}, '')}/api/v1/projects/#{project_id}/#{path}")
      request = Net::HTTP::Post.new(uri, { 'Authorization' => "Bearer #{api_key}", 'Content-Type' => 'application/json' })
      request.body = JSON.generate(payload)
      response = Net::HTTP.start(uri.hostname, uri.port, proxy, use_ssl: uri.scheme == 'https', open_timeout: 10, read_timeout: read_timeout) { |http| http.request(request) }
      raise RequestError.new(response, include_body: include_body) unless response.is_a?(Net::HTTPSuccess)
      JSON.parse(response.body)
    end

    def invoke(key, payload, cancellation: CancellationToken.new)
      invoke_handler(key, payload, cancellation, nil)
    end

    private def invoke_handler(key, payload, cancellation, context)
      raise ArgumentError, 'Job input must be a JSON object' unless payload.is_a?(Hash)
      callable, definition = @jobs.fetch(key.to_s)
      values = definition[:defaults].transform_keys(&:to_s).merge(payload.transform_keys(&:to_s))
      arguments = definition[:parameters].each_with_object({}) do |p, args|
        name = p.fetch(:name).to_s
        raise ArgumentError, "Missing input: #{name}" if p.fetch(:required, true) && !values.key?(name)
        args[name.to_sym] = values[name] if values.key?(name)
      end
      keywords = callable.parameters.filter_map { |kind, name| name if kind == :key || kind == :keyreq }
      arguments[:cancellation] = cancellation if keywords.include?(:cancellation)
      # A pre-existing explicit input declaration takes precedence over implicit injection.
      if keywords.include?(:event) && definition[:parameters].none? { |parameter| parameter.fetch(:name).to_s == 'event' }
        arguments[:event] = PlaceContextEvent.new(values)
      end
      if keywords.include?(:invocation_context)
        raise 'SDK data queries require an active worker invocation' unless context
        arguments[:invocation_context] = context
      end
      cancellation.check!
      previous = $stdout
      begin
        $stdout = $stderr
        callable.call(**arguments)
      ensure
        $stdout = previous
      end
    end

    def run
      if ['invoke-path', 'cancel', 'status'].include?(ARGV.first)
        raise ArgumentError, 'Usage: invoke-path URL PROJECT_ID PATH | cancel URL PROJECT_ID | status URL PROJECT_ID; JSON on stdin' unless ARGV.length == (ARGV.first == 'invoke-path' ? 4 : 3)
        @config = Config.new(endpoint: ARGV[1], project_id: ARGV[2], api_key: ENV.fetch('PLACECONTEXT_API_KEY'))
        input = JSON.parse($stdin.read)
        result = ARGV.first == 'invoke-path' ? invoke_path(ARGV[3], input) : ARGV.first == 'cancel' ? cancel(input) : get_run(input)
        puts JSON.generate(result)
        return
      end
      if ARGV.first == 'sync'
        unless [3, 4].include?(ARGV.length) && (ARGV.length == 3 || ARGV[3] == '--overwrite')
          raise ArgumentError, 'Usage: sync URL PROJECT_ID [--overwrite]; set PLACECONTEXT_API_KEY'
        end
        puts JSON.generate(sync(ARGV[1], ARGV[2], ENV.fetch('PLACECONTEXT_API_KEY'), overwrite: ARGV[3] == '--overwrite'))
        return
      end
      if ARGV == ['manifest']
        puts JSON.pretty_generate(manifest)
        return
      end
      if ARGV.first == 'worker'
        unless [3, 4].include?(ARGV.length) && (ARGV.length == 3 || ARGV[3] == '--once')
          raise ArgumentError, 'Usage: worker URL PROJECT_ID [--once]; set PLACECONTEXT_API_KEY'
        end
        serve(ARGV[1], ARGV[2], ENV.fetch('PLACECONTEXT_API_KEY'), once: ARGV[3] == '--once')
        return
      end
      if ARGV.length == 2 && ARGV.first == 'invoke'
        puts JSON.generate(invoke(ARGV[1], JSON.parse($stdin.read)))
        return
      end
      raise ArgumentError, 'Usage: manifest | sync URL PROJECT_ID [--overwrite] | worker URL PROJECT_ID [--once] | invoke FUNCTION'
    end

	private def query_data_for_lease(url, project_id, api_key, lease, name, parameters)
		origin = URI(url)
		host = origin.hostname
		loopback = host.casecmp?('localhost') || begin
			IPAddr.new(host).loopback?
		rescue IPAddr::InvalidAddressError
			false
		end
		raise ArgumentError, 'SDK data queries require HTTPS outside local loopback' unless origin.scheme == 'https' || loopback
		response = post(url, project_id, api_key, 'sdk/data/query',
			lease.merge(queryName: name, parameters: parameters), include_body: false, read_timeout: 12, proxy: nil)
		raise 'Invalid SDK data query result' unless response.is_a?(Hash)
		columns, rows, truncated = response.values_at('columns', 'rows', 'truncated')
		unless columns.is_a?(Array) && columns.all?(String) && rows.is_a?(Array) &&
				rows.all? { |row| row.is_a?(Array) && row.length == columns.length &&
					row.all? { |cell| cell.nil? || cell.is_a?(String) } } &&
				[true, false].include?(truncated)
			raise 'Invalid SDK data query result'
		end
		{ 'columns' => columns, 'rows' => rows, 'truncated' => truncated }
	rescue RequestError => error
		raise DataQueryError.new(error.status), cause: nil
	rescue JSON::ParserError, IOError, SystemCallError, SocketError, Timeout::Error, Net::ProtocolError, OpenSSL::SSL::SSLError
		raise DataQueryError.new, cause: nil
	end

    def serve(url = nil, project_id = nil, api_key = nil, once: false)
      sync(url, project_id, api_key)
      url, project_id, api_key = @config.endpoint, @config.project_id, @config.api_key
      warn "SDK '#{@package}' connected. Functions execute in this process."
      loop do
        work = post(url, project_id, api_key, 'sdk/claim', { package: @package })['work']
        unless work
          sleep 1
          next
        end
        lease = { id: work.fetch('id'), lease: work.fetch('lease') }
        cancellation = CancellationToken.new
        context = InvocationContext.new(cancellation) do |name, parameters|
          query_data_for_lease(url, project_id, api_key, lease, name, parameters)
        end
        heartbeat_error = nil
        stopped = false
        mutex = Mutex.new
        wake = ConditionVariable.new
        heartbeat = Thread.new do
          begin
            loop do
              break if mutex.synchronize { wake.wait(mutex, 2) unless stopped; stopped }
              post(url, project_id, api_key, 'sdk/heartbeat', lease)
            end
          rescue StandardError => error
            heartbeat_error = error
            cancellation.cancel
          end
        end
        begin
          completed = lease.merge(output: invoke_handler(work.fetch('function'), work.fetch('input'), cancellation, context))
          JSON.generate(completed)
        rescue StandardError => error
          completed = lease.merge(error: error.message[0, 4000])
        ensure
          context.complete
          mutex.synchronize { stopped = true; wake.signal }
          heartbeat.join
        end
        if heartbeat_error.is_a?(RequestError) && heartbeat_error.status == 409
          warn "SDK invocation cancelled: #{work['id']}"
        else
          raise heartbeat_error if heartbeat_error
          begin
            post(url, project_id, api_key, 'sdk/complete', completed)
          rescue RequestError => error
            raise unless error.status == 409
          end
          warn "SDK finished #{work['function']} (#{work['id']})."
        end
        return if once
      end
    end
  end
end

require_relative 'placecontext/queue_client'
