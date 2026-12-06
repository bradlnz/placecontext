-- Apply as the owner of a disposable project's SQL schema, never as a superuser.
-- Objects are invoker-owned; this script grants no permissions.
BEGIN;

CREATE TABLE warehouse_customers_v1 (
	customer_id text PRIMARY KEY CHECK (btrim(customer_id) <> '')
);

CREATE TABLE warehouse_orders_v1 (
	order_id text PRIMARY KEY CHECK (btrim(order_id) <> ''),
	source_version bigint NOT NULL CHECK (source_version > 0),
	customer_id text REFERENCES warehouse_customers_v1 (customer_id),
	business_day date,
	paid_cents bigint CHECK (paid_cents >= 0),
	CHECK ((customer_id IS NULL AND business_day IS NULL AND paid_cents IS NULL)
		OR (customer_id IS NOT NULL AND business_day IS NOT NULL AND paid_cents IS NOT NULL))
);

CREATE TABLE warehouse_order_days_v1 (
	business_day date PRIMARY KEY
);

CREATE TABLE warehouse_orders_publication_v1 (
	singleton boolean PRIMARY KEY CHECK (singleton),
	revision bigint NOT NULL DEFAULT 0,
	published_at timestamptz,
	source_observed_at timestamptz,
	refresh_failed boolean NOT NULL DEFAULT false,
	last_failure text
);

INSERT INTO warehouse_orders_publication_v1 (singleton) VALUES (true);

CREATE INDEX warehouse_orders_v1_business_day_idx ON warehouse_orders_v1 (business_day);

-- Caller is the project owner. Supply one explicit ordered source version per
-- order; a newer event is authoritative even if its business date is earlier.
CREATE FUNCTION publish_warehouse_order_v1(
	p_order_id text, p_source_version bigint, p_observed_at timestamptz,
	p_customer_id text, p_placed_at timestamptz, p_paid_cents bigint, p_deleted boolean
) RETURNS text
LANGUAGE plpgsql
SECURITY INVOKER
AS $body$
DECLARE
	current_order warehouse_orders_v1%ROWTYPE;
	target_day date;
BEGIN
	PERFORM 1 FROM warehouse_orders_publication_v1 WHERE singleton FOR UPDATE;

	IF p_order_id IS NULL OR btrim(p_order_id) = '' OR p_source_version IS NULL
		OR p_source_version <= 0 OR p_observed_at IS NULL OR NOT isfinite(p_observed_at)
		OR p_deleted IS NULL THEN
		UPDATE warehouse_orders_publication_v1 SET refresh_failed = true,
			last_failure = 'invalid event identity' WHERE singleton;
		RETURN 'rejected';
	END IF;

	SELECT * INTO current_order FROM warehouse_orders_v1 WHERE order_id = p_order_id;
	IF FOUND AND p_source_version < current_order.source_version THEN
		RETURN 'stale';
	END IF;

	IF p_deleted THEN
		IF p_customer_id IS NOT NULL OR p_placed_at IS NOT NULL OR p_paid_cents IS NOT NULL THEN
			UPDATE warehouse_orders_publication_v1 SET refresh_failed = true,
				last_failure = 'tombstone contains values' WHERE singleton;
			RETURN 'rejected';
		END IF;
	ELSE
		IF p_customer_id IS NULL OR p_placed_at IS NULL OR NOT isfinite(p_placed_at)
			OR p_paid_cents IS NULL OR p_paid_cents < 0 OR NOT EXISTS (
				SELECT 1 FROM warehouse_customers_v1 WHERE customer_id = p_customer_id
			) THEN
			UPDATE warehouse_orders_publication_v1 SET refresh_failed = true,
				last_failure = 'invalid order or unknown customer' WHERE singleton;
			RETURN 'rejected';
		END IF;
		target_day := (p_placed_at AT TIME ZONE 'Australia/Brisbane')::date;
	END IF;

	IF p_source_version = current_order.source_version THEN
		IF ROW(p_customer_id, target_day, p_paid_cents) IS NOT DISTINCT FROM
			ROW(current_order.customer_id, current_order.business_day, current_order.paid_cents) THEN
			RETURN 'duplicate';
		END IF;
		UPDATE warehouse_orders_publication_v1 SET refresh_failed = true,
			last_failure = 'conflicting event version' WHERE singleton;
		RETURN 'rejected';
	END IF;

	IF target_day IS NOT NULL THEN
		INSERT INTO warehouse_order_days_v1 VALUES (target_day) ON CONFLICT DO NOTHING;
	END IF;

	INSERT INTO warehouse_orders_v1 VALUES
		(p_order_id, p_source_version, p_customer_id, target_day, p_paid_cents)
	ON CONFLICT (order_id) DO UPDATE SET
		source_version = excluded.source_version, customer_id = excluded.customer_id,
		business_day = excluded.business_day, paid_cents = excluded.paid_cents;

	UPDATE warehouse_orders_publication_v1
	SET revision = revision + 1, published_at = clock_timestamp(),
		source_observed_at = greatest(source_observed_at, p_observed_at),
		refresh_failed = false, last_failure = NULL
	WHERE singleton;
	RETURN 'published';
END;
$body$;

REVOKE EXECUTE ON FUNCTION publish_warehouse_order_v1(text, bigint, timestamptz, text, timestamptz, bigint, boolean) FROM PUBLIC;

-- Both consumers use this view. Keep days after the final order is removed,
-- so the last order's deletion is distinguishable from a missing date.
CREATE VIEW warehouse_daily_paid_orders_v1 WITH (security_invoker = true) AS
SELECT d.business_day, coalesce(sum(o.paid_cents), 0) AS paid_order_total_cents,
	'AUD'::text AS currency, 'orders-v1'::text AS model_version,
	p.revision AS publication_revision, p.published_at, p.source_observed_at,
	p.refresh_failed
FROM warehouse_order_days_v1 d
CROSS JOIN warehouse_orders_publication_v1 p
LEFT JOIN warehouse_orders_v1 o USING (business_day)
GROUP BY d.business_day, p.revision, p.published_at, p.source_observed_at, p.refresh_failed;

COMMIT;
