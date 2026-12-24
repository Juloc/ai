-- Which ready-made order (docs/GATEWAY.md, "Presets") an app's order came from: 'save', 'even' or 'best'. null: set by hand, cut by a narrowing, or no order. (032 is another change's number.)
alter table ai_apps add column order_preset text check (order_preset in ('save', 'even', 'best'));
