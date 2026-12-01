import { setTimeout as delay } from 'node:timers/promises';
import { App } from '../node/index.mjs';

export const app = new App('orders-node');
class Orders {
  static prepare = app.job('prepare', async ({ customer, quantity }) => ({ customer, quantity }), {
    parameters: [{ name: 'customer', type: 'text', required: false }, { name: 'quantity', type: 'integer', required: false }],
    defaults: { customer: 'Ada', quantity: 2 }, stepKey: 'prepare', nextStep: 'review',
  });
  static review = app.agent('review', { instructions: 'Review this order and explain any concerns.', responseField: 'review', agentProvider: 'external', stepKey: 'review', nextStep: 'approval' });
  static approval = app.human('approval', { instructions: 'Approve this order?', responseField: 'approved', responseType: 'yesNo', stepKey: 'approval', nextStep: 'complete' });
  static complete = app.job('complete', async ({ customer, approved }) => ({ customer, approved, status: 'complete' }), {
    parameters: [{ name: 'customer', type: 'text', required: false }, { name: 'approved', type: 'checkbox', required: false }],
    defaults: { customer: 'Ada', approved: false }, stepKey: 'complete', when: 'eq:approved:true', nextStep: '$end', elseStep: 'decline',
  });
  static decline = app.job('decline', async ({ customer }) => ({ customer, approved: false, status: 'declined' }), {
    parameters: [{ name: 'customer', type: 'text', required: false }],
    defaults: { customer: 'Ada' }, stepKey: 'decline', nextStep: '$end',
  });
}
app.workflow('order', Orders, { name: 'SDK order approval (Node)' });

class CancellationExample {
  static wait = app.job('wait', async ({ seconds }, { signal }) => { await delay(seconds * 1000, undefined, { signal }); return { finished: true }; }, {
    parameters: [{ name: 'seconds', type: 'integer', required: false }], defaults: { seconds: 60 }, order: 1,
  });
}
app.workflow('cancellation', CancellationExample, { name: 'SDK cancellation (Node)' });

if (process.argv[1] && import.meta.url === (await import('node:url')).pathToFileURL(process.argv[1]).href) await app.run();
