# Batch 78

- GET /api/pricing/costs/export.xlsx: `dhole.pricing.costs.export` (replaces PricingConstants.Scopes.CostView).
- GET /api/pricing/costs/{costId:guid}: `dhole.pricing.costs.view-detail` (replaces PricingConstants.Scopes.CostView).
- GET /api/pricing/costs/{costId:guid}/route-ports: `dhole.pricing.costs.view-route-ports` (replaces PricingScopeNames.CostView).
- PUT /api/pricing/costs/{costId:guid}/route-ports: `dhole.pricing.costs.edit-route-ports` (replaces PricingScopeNames.CostUpdate).
- GET /api/pricing/costs/payees: `dhole.pricing.costs.view-payees` (replaces PricingScopeNames.CostView).
- GET /api/pricing/costs/{costId:guid}/payee: `dhole.pricing.costs.view-payee` (replaces PricingScopeNames.CostView).
- PUT /api/pricing/costs/{costId:guid}/payee: `dhole.pricing.costs.edit-payee` (replaces PricingScopeNames.CostUpdate).
- POST /api/pricing/logistics-news/: `dhole.pricing.logistics-news.create` (replaces PricingConstants.Scopes.ImportFclRateReview).
- POST /api/pricing/logistics-news/{newsId:guid}/reprocess: `dhole.pricing.logistics-news.reprocess` (replaces PricingConstants.Scopes.ImportFclRateReview).
- PUT /api/pricing/logistics-news/{newsId:guid}/active: `dhole.pricing.logistics-news.set-active` (replaces PricingConstants.Scopes.ImportFclRateReview).

Cost and news handlers unchanged. Shared workspace selectors/realtime and news reads remain separately pending; verify dependent form actions, service callers and staging before promotion.
