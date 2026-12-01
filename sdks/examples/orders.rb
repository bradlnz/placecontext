require_relative '../ruby/lib/placecontext'

APP = PlaceContext::App.new('orders-ruby')
class Orders
  Prepare = APP.job('prepare', parameters: [{ name: 'customer', type: 'text', required: false }, { name: 'quantity', type: 'integer', required: false }],
    defaults: { customer: 'Ada', quantity: 2 }, step_key: 'prepare', next_step: 'review') { |customer:, quantity:| { customer: customer, quantity: quantity } }
  Review = APP.agent('review', instructions: 'Review this order and explain any concerns.', response_field: 'review', provider: 'external', step_key: 'review', next_step: 'approval')
  Approval = APP.human('approval', instructions: 'Approve this order?', response_field: 'approved', response_type: 'yesNo', step_key: 'approval', next_step: 'complete')
  Complete = APP.job('complete', parameters: [{ name: 'customer', type: 'text', required: false }, { name: 'approved', type: 'checkbox', required: false }],
    defaults: { customer: 'Ada', approved: false }, step_key: 'complete', when_condition: 'eq:approved:true', next_step: '$end', else_step: 'decline') { |customer:, approved:| { customer: customer, approved: approved, status: 'complete' } }
  Decline = APP.job('decline', parameters: [{ name: 'customer', type: 'text', required: false }],
    defaults: { customer: 'Ada' }, step_key: 'decline', next_step: '$end') { |customer:| { customer: customer, approved: false, status: 'declined' } }
end
APP.workflow('order', Orders, name: 'SDK order approval (Ruby)')

class CancellationExample
  Wait = APP.job('wait', parameters: [{ name: 'seconds', type: 'integer', required: false }], defaults: { seconds: 60 },
    order: 1) { |cancellation:, seconds:| cancellation.wait(seconds); { finished: true } }
end
APP.workflow('cancellation', CancellationExample, name: 'SDK cancellation (Ruby)')

APP.run if $PROGRAM_NAME == __FILE__
