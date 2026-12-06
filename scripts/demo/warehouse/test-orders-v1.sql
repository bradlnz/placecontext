BEGIN;

INSERT INTO warehouse_customers_v1 VALUES ('customer-1');

DO $body$
DECLARE
	amount numeric;
	result text;
BEGIN
	result := publish_warehouse_order_v1('order-1', 1, '2026-12-06 15:00Z',
		'customer-1', '2026-12-06 15:00Z', 1000, false);
	ASSERT result = 'published';
	SELECT paid_order_total_cents INTO amount FROM warehouse_daily_paid_orders_v1
		WHERE business_day = '2026-12-07';
	ASSERT amount = 1000, 'Brisbane business day and cents';

	result := publish_warehouse_order_v1('order-1', 1, '2026-12-06 15:00Z',
		'customer-1', '2026-12-06 15:00Z', 1000, false);
	ASSERT result = 'duplicate';
	ASSERT (SELECT revision = 1 FROM warehouse_orders_publication_v1);

	result := publish_warehouse_order_v1('order-1', 2, '2026-12-07 16:00Z',
		'missing-customer', '2026-12-06 15:00Z', 1250, false);
	ASSERT result = 'rejected';
	ASSERT (SELECT paid_order_total_cents = 1000 AND refresh_failed
		AND publication_revision = 1 AND source_observed_at = '2026-12-06 15:00Z'
		FROM warehouse_daily_paid_orders_v1);

	result := publish_warehouse_order_v1('order-1', 2, '2026-12-07 16:00Z',
		'customer-1', '2026-12-06 15:00Z', 1250, false);
	ASSERT result = 'published';
	ASSERT (SELECT paid_order_total_cents = 1250 AND NOT refresh_failed AND publication_revision = 2
		FROM warehouse_daily_paid_orders_v1);

	result := publish_warehouse_order_v1('order-1', 2, '2026-12-07 16:00Z',
		'customer-1', '2026-12-06 15:00Z', 1500, false);
	ASSERT result = 'rejected';
	ASSERT (SELECT paid_order_total_cents = 1250 AND refresh_failed AND publication_revision = 2
		FROM warehouse_daily_paid_orders_v1);

	result := publish_warehouse_order_v1('order-1', 3, '2026-12-08 16:00Z', NULL, NULL, NULL, true);
	ASSERT result = 'published';
	ASSERT (SELECT paid_order_total_cents = 0 AND NOT refresh_failed AND publication_revision = 3
		FROM warehouse_daily_paid_orders_v1);

	result := publish_warehouse_order_v1('order-1', 2, '2026-12-07 16:00Z',
		'customer-1', '2026-12-06 15:00Z', 1250, false);
	ASSERT result = 'stale';
	ASSERT (SELECT paid_order_total_cents = 0 AND publication_revision = 3 FROM warehouse_daily_paid_orders_v1);

	RAISE NOTICE 'Warehouse order publication checks passed';
END;
$body$;

ROLLBACK;
SELECT 'warehouse_acceptance_pass' AS test_result;
