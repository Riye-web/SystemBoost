// For the tests: complete seller details (made up), without which nothing is for sale (index.js sellerBlocked).
//   import { SELLER_SET } from "./fake_seller.mjs";  kv.set("config:support", SELLER_SET);
export const SELLER_SET = JSON.stringify({ seller: { name: "Test Seller", rep: "Test Rep", address: "Test Address 1", bizNo: "123-45-67891", mailOrderNo: "2026-Test-0000",
                                                     email: "seller@example.com", phone: "02-0000-0000", hours: "" } });
