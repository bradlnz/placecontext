-- Disposable site-monitoring data. The caller sets the sandbox project schema.
SET search_path TO :"project_schema";
CREATE TABLE site_monitoring (
	bucket integer NOT NULL,
	sampled_at timestamptz NOT NULL,
	service text NOT NULL,
	requests integer NOT NULL,
	errors integer NOT NULL,
	latency_ms integer NOT NULL,
	state integer NOT NULL,
	PRIMARY KEY (bucket, service)
);

INSERT INTO site_monitoring
SELECT bucket, timestamptz '2026-12-07 08:00:00+00' + bucket * interval '10 minutes',
	service, 850 + bucket * 53 + (bucket * 47 % 370) + offset_no * 190,
	3 + (bucket * 7 + offset_no * 3) % 12 + CASE WHEN bucket BETWEEN 8 AND 10 AND offset_no = 0 THEN 105 ELSE 0 END,
	75 + (bucket * 43 + offset_no * 23) % 90 + CASE WHEN bucket BETWEEN 8 AND 10 AND offset_no = 0 THEN 160 ELSE 0 END,
	CASE WHEN bucket = 9 AND offset_no = 0 THEN 0
		WHEN bucket BETWEEN 8 AND 10 AND offset_no < 2 THEN 1
		WHEN bucket BETWEEN 14 AND 15 AND offset_no = 2 THEN 1
		ELSE 2 END
FROM generate_series(0, 17) AS bucket
CROSS JOIN (VALUES ('Edge', 0), ('API', 1), ('Web', 2)) AS services(service, offset_no);

GRANT SELECT ON site_monitoring TO :"project_schema";
