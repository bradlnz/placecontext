-- Synthetic sales for browser tests; set project_schema to a disposable project.
SET search_path TO :"project_schema";

CREATE TABLE sales_sample (
	order_date date NOT NULL,
	category text NOT NULL,
	channel text NOT NULL,
	units integer NOT NULL,
	unit_price_cents integer NOT NULL
);

INSERT INTO sales_sample
SELECT date '2026-01-01' + (n || ' months')::interval + day_offset * interval '1 day',
	category, channel, 5 + (n * 9 + day_offset * 7 + sort_order * 3 + channel_offset) % 24 + n,
	unit_price_cents
FROM generate_series(0, 8) AS n
CROSS JOIN (VALUES (3), (12), (20)) AS sample_days(day_offset)
CROSS JOIN (VALUES ('Accessories', 4500, 0), ('Furniture', 17500, 1), ('Lighting', 8200, 2), ('Storage', 6200, 3))
	AS products(category, unit_price_cents, sort_order)
CROSS JOIN (VALUES ('Online', 0), ('Store', 7), ('Wholesale', 16)) AS channels(channel, channel_offset);

GRANT SELECT ON sales_sample TO :"project_schema";
