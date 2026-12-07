-- Fictional industrial telemetry. Every reading covers one hour; timestamps are UTC.
CREATE TABLE IF NOT EXISTS sites (
    site_id integer PRIMARY KEY, name text NOT NULL, region text NOT NULL,
    capacity integer NOT NULL CHECK (capacity > 0)
);
CREATE TABLE IF NOT EXISTS assets (
    asset_id integer PRIMARY KEY, site_id integer NOT NULL REFERENCES sites,
    name text NOT NULL, kind text NOT NULL
);
CREATE TABLE IF NOT EXISTS asset_readings (
    asset_id integer NOT NULL REFERENCES assets, recorded_at timestamptz NOT NULL,
    state text NOT NULL CHECK (state IN ('Running','Idle','Maintenance','Offline')),
    utilisation_pct numeric NOT NULL CHECK (utilisation_pct BETWEEN 0 AND 100),
    energy_kwh numeric NOT NULL CHECK (energy_kwh >= 0),
    temperature_c numeric NOT NULL, vibration_mm_s numeric NOT NULL CHECK (vibration_mm_s >= 0),
    PRIMARY KEY (recorded_at, asset_id)
);
CREATE TABLE IF NOT EXISTS environment_readings (
    site_id integer NOT NULL REFERENCES sites, recorded_at timestamptz NOT NULL,
    air_temperature_c numeric NOT NULL, dust_ug_m3 numeric NOT NULL,
    noise_db numeric NOT NULL, water_kl numeric NOT NULL CHECK (water_kl >= 0),
    PRIMARY KEY (recorded_at, site_id)
);
CREATE TABLE IF NOT EXISTS site_shifts (
    site_id integer NOT NULL REFERENCES sites, started_at timestamptz NOT NULL,
    shift text NOT NULL, workers integer NOT NULL, inducted integer NOT NULL,
    inspections integer NOT NULL, passed integer NOT NULL,
    PRIMARY KEY (started_at, site_id),
    CHECK (inducted BETWEEN 0 AND workers), CHECK (passed BETWEEN 0 AND inspections)
);
CREATE TABLE IF NOT EXISTS alerts (
    alert_id integer PRIMARY KEY, asset_id integer NOT NULL REFERENCES assets,
    opened_at timestamptz NOT NULL, resolved_at timestamptz,
    severity text NOT NULL, category text NOT NULL,
    CHECK (resolved_at IS NULL OR resolved_at >= opened_at)
);

INSERT INTO sites
SELECT n, (ARRAY['North Quay','Rivergate','West Ridge','Portside','Greenbank','Redlands',
    'East Junction','Cedar Creek','South Works','Hillcrest','Bayview','Ironbark'])[n],
    (ARRAY['Metro','Coastal','Inland'])[1+(n-1)%3], 90+n*8
FROM generate_series(1,12) n ON CONFLICT DO NOTHING;
INSERT INTO assets
SELECT n, 1+(n-1)/20, 'Asset '||lpad(n::text,3,'0'),
    (ARRAY['Excavator','Crane','Generator','Pump','Conveyor','Compressor'])[1+(n-1)%6]
FROM generate_series(1,240) n ON CONFLICT DO NOTHING;

INSERT INTO asset_readings
SELECT asset_id, as_of - (2159-h)*interval '1 hour', state,
    CASE WHEN state='Running' THEN round((62+26*sin(h*.13+asset_id*.7))::numeric,2) ELSE 0 END,
    round((CASE WHEN state='Running' THEN 12+asset_id%18+8*sin(h*.13+asset_id*.7)
                WHEN state='Idle' THEN 1.5 ELSE .2 END)::numeric,2),
    round((CASE WHEN state='Running' THEN 55 ELSE 26 END+7*sin(h*.19+asset_id))::numeric,2),
    round((CASE WHEN state='Running' THEN 2.4 ELSE .3 END+.25*sin(h*.09+asset_id))::numeric,2)
FROM assets CROSS JOIN generate_series(0,2159) h CROSS JOIN demo_clock
CROSS JOIN LATERAL (SELECT CASE WHEN (h+asset_id*17)%173<2 THEN 'Offline'
    WHEN (h+asset_id*7)%113<4 THEN 'Maintenance'
    WHEN (h+asset_id)%24<6 THEN 'Idle' ELSE 'Running' END AS state) s
ON CONFLICT DO NOTHING;

INSERT INTO environment_readings
SELECT site_id, as_of - (2159-h)*interval '1 hour',
    round((24+7*sin(h*pi()/12)+site_id*.3)::numeric,2),
    round((19+site_id*1.8+12*(1+sin(h*.11+site_id))+
        CASE WHEN (h+site_id)%71<5 THEN 38 ELSE 0 END)::numeric,2),
    round((58+site_id*.6+10*(1+sin(h*.15+site_id)))::numeric,2),
    round((2+site_id*.2+1.5*(1+sin(h*pi()/12)))::numeric,2)
FROM sites CROSS JOIN generate_series(0,2159) h CROSS JOIN demo_clock
ON CONFLICT DO NOTHING;

INSERT INTO site_shifts
SELECT site_id, date_trunc('day',as_of) - (89-d)*interval '1 day' + shift_no*interval '8 hours',
    (ARRAY['Night','Day','Evening'])[shift_no+1],
    50+site_id*3+(d*7+shift_no*13)%25, 50+site_id*3+(d*7+shift_no*13)%25-(d+site_id)%4,
    10+(d+site_id)%8, 10+(d+site_id)%8-(d+site_id+shift_no)%3
FROM sites CROSS JOIN generate_series(0,89) d CROSS JOIN generate_series(0,2) shift_no
CROSS JOIN demo_clock
WHERE date_trunc('day',as_of) - (89-d)*interval '1 day' + shift_no*interval '8 hours' <= as_of
ON CONFLICT DO NOTHING;

INSERT INTO alerts
SELECT n, 1+(n*37)%240, as_of-(1800-n)*interval '72 minutes',
    CASE WHEN n%19=0 OR n>1795 THEN NULL
         ELSE least(as_of,as_of-(1800-n)*interval '72 minutes'+(15+n%600)*interval '1 minute') END,
    (ARRAY['Info','Warning','Warning','Critical'])[1+n%4],
    (ARRAY['High temperature','Vibration','Dust exceedance','Noise exceedance','Connectivity','Inspection overdue'])[1+n%6]
FROM generate_series(1,1800) n CROSS JOIN demo_clock ON CONFLICT DO NOTHING;

CREATE INDEX IF NOT EXISTS alerts_opened_idx ON alerts(opened_at);
CREATE INDEX IF NOT EXISTS shifts_started_idx ON site_shifts(started_at);
