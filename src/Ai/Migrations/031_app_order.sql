-- What an app uses first (docs/CLAUDE-BRIDGE-PLAN.md, section 3): at most five models in an order, and how the order is read ('order': as written; 'room': the plan with the most left first). An app without an order behaves as before,
-- with its fallback model; the order is NOT filled from it. null: no order; an empty list: narrowing took every entry away, and the app gets no model from an order until one is set (never back to "no order" by itself).
alter table ai_apps add column model_order text[] check (cardinality(model_order) <= 5);
alter table ai_apps add column order_mode text not null default 'order' check (order_mode in ('order', 'room'));
-- The amount the owner types in for a provider that names no rest itself, in whole US dollars a month; only for showing what is left (estimated).
alter table ai_providers add column monthly_dollars integer check (monthly_dollars between 0 and 10000);
