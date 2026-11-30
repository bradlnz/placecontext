import { setTimeout as delay } from 'node:timers/promises';
import { App } from '../node/index.mjs';

export const app = new App('orders-node');
class Orders {
  static prepare = app.job('prepare', async ({ customer, quantity }) => ({ customer, quantity }), {
    parameters: [{ name: 'customer', type: 'text', required: false }, { name: 'quantity', type: 'integer', required: false }],
    defaults: { customer: 'Ada', quantity: 2 }, order: 1,
  });
  static review = app.agent('review', { instructions: 'Review this order and explain any concerns.', responseField: 'review', agentProvider: 'external', order: 2 });
  static approval = app.human('approval', { instructions: 'Approve this order?', responseField: 'approved', responseType: 'yesNo', order: 3 });
  static complete = app.job('complete', async ({ customer, approved }) => ({ customer, approved, status: 'complete' }), {
    parameters: [{ name: 'customer', type: 'text', required: false }, { name: 'approved', type: 'checkbox', required: false }],
    defaults: { customer: 'Ada', approved: false }, order: 4, when: 'eq:approved:true',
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
