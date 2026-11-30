require_relative '../ruby/lib/placecontext'

APP = PlaceContext::App.new('orders-ruby')
class Orders
  Prepare = APP.job('prepare', parameters: [{ name: 'customer', type: 'text', required: false }, { name: 'quantity', type: 'integer', required: false }],
    defaults: { customer: 'Ada', quantity: 2 }, order: 1) { |customer:, quantity:| { customer: customer, quantity: quantity } }
  Review = APP.agent('review', instructions: 'Review this order and explain any concerns.', response_field: 'review', provider: 'external', order: 2)
  Approval = APP.human('approval', instructions: 'Approve this order?', response_field: 'approved', response_type: 'yesNo', order: 3)
  Complete = APP.job('complete', parameters: [{ name: 'customer', type: 'text', required: false }, { name: 'approved', type: 'checkbox', required: false }],
    defaults: { customer: 'Ada', approved: false }, order: 4, when_condition: 'eq:approved:true') { |customer:, approved:| { customer: customer, approved: approved, status: 'complete' } }
end
APP.workflow('order', Orders, name: 'SDK order approval (Ruby)')

class CancellationExample
  Wait = APP.job('wait', parameters: [{ name: 'seconds', type: 'integer', required: false }], defaults: { seconds: 60 },
    order: 1) { |cancellation:, seconds:| cancellation.wait(seconds); { finished: true } }
end
APP.workflow('cancellation', CancellationExample, name: 'SDK cancellation (Ruby)')

APP.run if $PROGRAM_NAME == __FILE__
