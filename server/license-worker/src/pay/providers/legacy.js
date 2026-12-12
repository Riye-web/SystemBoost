// The two payment paths that existed before the payment layer, described behind the same registry so the layer can
// list them and send a cancellation to the right place. Their own routes stay where they were (src/index.js):
//   manual       계좌이체 · 직접 결제: the seller's payment links (POST /order), "I paid" notes, the seller approves in
//                the dashboard; refunds are paid back by hand (support.js "환불 완료"). No API, no webhook.
//   lemonsqueezy Lemon Squeezy card subscriptions (POST /webhook/lemonsqueezy, X-Signature HMAC). Kept working for the
//                subscriptions and keys that may exist; not extended: the service takes no new sign-ups and stops on
//                2027-03-31.
export const manual = {
  id: "manual",
  name: "계좌이체 · 직접 결제",
  legacy: true,
  configured: async (env, deps) => Object.keys(await deps.payLinks(env)).length > 0,
};
export const lemonsqueezy = {
  id: "lemonsqueezy",
  name: "Lemon Squeezy (종료 예정, 2027-03-31)",
  legacy: true,
  configured: async env => !!(env.LS_API_KEY && env.LS_SIGNING_SECRET),
  // index.js cancelSubscription's Lemon Squeezy part (DELETE /v1/subscriptions/<id>)
  cancel: (env, deps, sub, why) => deps.lsCancel(env, sub, why),
};
