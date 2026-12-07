#!/usr/bin/env python3
"""Seed a separate industrial-site monitoring demo in the local development database."""
import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import uuid

from seed_ecommerce import insert, literal, psql

NAMESPACE = uuid.UUID('28386553-c216-4957-861c-276419549402')
PROJECT_NAME = 'SiteWatch · Industrial monitoring demo'
CONTAINER = 'devcontext-validation-postgres'
TABLES = ['sites', 'assets', 'asset_readings', 'environment_readings', 'site_shifts', 'alerts']
VIEWS = {
    'latest_assets': 'SELECT r.*, a.site_id, a.name, a.kind FROM assets a JOIN asset_readings r USING(asset_id) WHERE recorded_at=(SELECT max(recorded_at) FROM asset_readings)',
    'latest_shifts': 'SELECT s.* FROM site_shifts s WHERE started_at=(SELECT max(started_at) FROM site_shifts)',
}
# Explicit columns keep the SQL result and cached chart series in the same order.
CHARTS = [
    ('sites', 'Monitored sites', 'number', "SELECT 'Sites' AS chart_label,count(*) AS value FROM sites", ['value']),
    ('assets', 'Connected assets', 'number', "SELECT 'Assets' AS chart_label,count(*) AS value FROM latest_assets WHERE state<>'Offline'", ['value']),
    ('workers', 'Workers · latest shift', 'number', "SELECT 'Workers' AS chart_label,sum(workers) AS value FROM latest_shifts", ['value']),
    ('alerts', 'Open critical alerts', 'number', "SELECT 'Critical' AS chart_label,count(*) AS value FROM alerts WHERE resolved_at IS NULL AND severity='Critical'", ['value']),
    ('availability', 'Fleet availability · %', 'gauge', "SELECT 'Available' AS chart_label,round(100.0*count(*) FILTER(WHERE state IN ('Running','Idle'))/count(*),1) AS value FROM latest_assets", ['value']),
    ('induction', 'Induction compliance · %', 'gauge', "SELECT 'Inducted' AS chart_label,round(100.0*sum(inducted)/sum(workers),1) AS value FROM latest_shifts", ['value']),
    ('inspections', 'Inspection pass rate · %', 'gauge', "SELECT 'Passed' AS chart_label,round(100.0*sum(passed)/sum(inspections),1) AS value FROM latest_shifts", ['value']),
    ('energy', 'Daily energy · kWh · 24 days', 'area', "SELECT to_char(recorded_at AT TIME ZONE 'UTC','YYYY-MM-DD') AS chart_label,sum(energy_kwh) AS kwh FROM asset_readings WHERE recorded_at >= (SELECT date_trunc('day',max(recorded_at))-interval '23 days' FROM asset_readings) GROUP BY 1 ORDER BY 1", ['kwh']),
    ('fleet', 'Fleet state · latest reading', 'donut', "SELECT state AS chart_label,count(*) AS assets FROM latest_assets GROUP BY 1 ORDER BY 1", ['assets']),
    ('utilisation', 'Utilisation by site · %', 'bar-gauge', "SELECT s.name AS chart_label,round(avg(a.utilisation_pct),1) AS utilisation FROM latest_assets a JOIN sites s USING(site_id) GROUP BY 1 ORDER BY 1", ['utilisation']),
    ('site_energy', 'Energy by site · MWh · 90 days', 'bar', "SELECT s.name AS chart_label,round(sum(r.energy_kwh)/1000,1) AS mwh FROM asset_readings r JOIN assets a USING(asset_id) JOIN sites s USING(site_id) GROUP BY 1 ORDER BY 2 DESC", ['mwh']),
    ('temperature', 'Air temperature · °C · 24 hours', 'line', "SELECT to_char(recorded_at AT TIME ZONE 'UTC','MM-DD HH24:MI') AS chart_label,round(avg(air_temperature_c) FILTER(WHERE s.region='Metro'),1) AS metro,round(avg(air_temperature_c) FILTER(WHERE s.region='Coastal'),1) AS coastal,round(avg(air_temperature_c) FILTER(WHERE s.region='Inland'),1) AS inland FROM environment_readings JOIN sites s USING(site_id) WHERE recorded_at>(SELECT max(recorded_at)-interval '24 hours' FROM environment_readings) GROUP BY 1 ORDER BY 1", ['metro','coastal','inland']),
    ('dust', 'Dust by site · µg/m³ · latest', 'bar', "SELECT s.name AS chart_label,dust_ug_m3 AS dust FROM environment_readings JOIN sites s USING(site_id) WHERE recorded_at=(SELECT max(recorded_at) FROM environment_readings) ORDER BY 2 DESC", ['dust']),
    ('noise', 'Noise by site · dB · latest', 'bar', "SELECT s.name AS chart_label,noise_db AS noise FROM environment_readings JOIN sites s USING(site_id) WHERE recorded_at=(SELECT max(recorded_at) FROM environment_readings) ORDER BY 2 DESC", ['noise']),
    ('water', 'Daily water · kL · 24 days', 'time-bars', "SELECT to_char(recorded_at AT TIME ZONE 'UTC','YYYY-MM-DD') AS chart_label,round(sum(water_kl),1) AS water FROM environment_readings WHERE recorded_at >= (SELECT date_trunc('day',max(recorded_at))-interval '23 days' FROM environment_readings) GROUP BY 1 ORDER BY 1", ['water']),
    ('severity', 'Open alerts by site and severity', 'stacked', "SELECT s.name AS chart_label,count(*) FILTER(WHERE severity='Info') AS info,count(*) FILTER(WHERE severity='Warning') AS warning,count(*) FILTER(WHERE severity='Critical') AS critical FROM sites s LEFT JOIN assets a USING(site_id) LEFT JOIN alerts al ON al.asset_id=a.asset_id AND al.resolved_at IS NULL GROUP BY 1 ORDER BY 1", ['info','warning','critical']),
    ('heatmap', 'Alerts by hour · UTC · 90 days', 'heatmap', "SELECT lpad(extract(hour FROM opened_at AT TIME ZONE 'UTC')::text,2,'0') AS chart_label,count(*) FILTER(WHERE severity='Info') AS info,count(*) FILTER(WHERE severity='Warning') AS warning,count(*) FILTER(WHERE severity='Critical') AS critical FROM alerts GROUP BY 1 ORDER BY 1", ['info','warning','critical']),
    ('categories', 'Alert causes · 90 days', 'bar', "SELECT category AS chart_label,count(*) AS alerts FROM alerts GROUP BY 1 ORDER BY 2 DESC,1", ['alerts']),
    ('workforce', 'Daily workforce · 24 days', 'line', "SELECT to_char(started_at AT TIME ZONE 'UTC','YYYY-MM-DD') AS chart_label,sum(workers) FILTER(WHERE shift='Night') AS night,coalesce(sum(workers) FILTER(WHERE shift='Day'),0) AS day,coalesce(sum(workers) FILTER(WHERE shift='Evening'),0) AS evening FROM site_shifts WHERE started_at >= (SELECT date_trunc('day',max(started_at))-interval '23 days' FROM site_shifts) GROUP BY 1 ORDER BY 1", ['night','day','evening']),
    ('equipment', 'Equipment mix · 240 assets', 'pie', "SELECT kind AS chart_label,count(*) AS assets FROM assets GROUP BY 1 ORDER BY 1", ['assets']),
]


def identity(name):
    return str(uuid.uuid5(NAMESPACE, name))


def seed_sql(tenant, as_of):
    uuid.UUID(tenant)
    project = identity(tenant + '/project')
    schema = 'proj_' + project.replace('-', '')
    sql = ['BEGIN;', "SET LOCAL TIME ZONE 'UTC';",
           "SELECT pg_advisory_xact_lock(hashtext('sitewatch-monitoring-demo'));",
           insert('public.projects', [dict(Id=project, TenantId=tenant, Name=PROJECT_NAME,
                  Path='/demos/sitewatch-monitoring', Status='Registered', DiscoveredAt=as_of, RegisteredAt=as_of)]),
           # Reuse the original anchor so reruns never shift the historical sample.
           f'CREATE TEMP TABLE demo_clock ON COMMIT DROP AS SELECT "RegisteredAt" AS as_of FROM public.projects WHERE "Id"={literal(project)};',
           'ANALYZE demo_clock;',
           f'CREATE SCHEMA IF NOT EXISTS "{schema}";',
           f'DO $$ BEGIN CREATE ROLE "{schema}" NOLOGIN; EXCEPTION WHEN duplicate_object THEN NULL; END $$;',
           f'GRANT USAGE, CREATE ON SCHEMA "{schema}" TO "{schema}";',
           f'GRANT SELECT ON demo_clock TO "{schema}";',
           f'SET LOCAL ROLE "{schema}"; SET LOCAL search_path TO "{schema}";',
           Path(__file__).with_name('site_monitoring.sql').read_text()]
    for name, query in VIEWS.items():
        sql.append(f"DO $demo$ BEGIN IF to_regclass('{schema}.{name}') IS NULL THEN EXECUTE {literal('CREATE VIEW '+name+' AS '+query)}; END IF; END $demo$;")
    sql.extend(f'ANALYZE {table};' for table in TABLES)
    sql.append('RESET ROLE;')
    chart_ids = []
    sizes = {}
    for key, title, kind, query, series in CHARTS:
        chart_id = identity(tenant+'/chart/'+key)
        chart_ids.append(chart_id)
        sizes[chart_id] = 'square' if kind in ('number', 'gauge') else 'large'
        spec = f"jsonb_build_object('type',{literal(kind)},'title',{literal(title)},'sql',{literal(query)},'labels',jsonb_agg(chart_label),'series',jsonb_build_array(" + ','.join(
            f"jsonb_build_object('name',{literal(column)},'values',jsonb_agg({column}))" for column in series) + '))'
        sql.append(f'''WITH data AS ({query})
INSERT INTO public.project_charts ("Id","TenantId","ProjectId","TableName","Html","GeneratedAt")
SELECT {literal(chart_id)}, {literal(tenant)}, {literal(project)}, {literal('sql:'+title)},
    ({spec})::text, (SELECT as_of FROM demo_clock) FROM data ON CONFLICT DO NOTHING;''')
        sql.append(insert('public.saved_queries', [dict(Id=identity(tenant+'/query/'+key),
            TenantId=tenant, ProjectId=project, Name=title, Sql=query, CreatedAt=as_of, UpdatedAt=as_of)]))
    settings = dict(Instructions='This is a fictional industrial monitoring demo with 90 days of synthetic data, not live sensors. All times are UTC. Use the SQL tables to explain site conditions. Thresholds are illustrative, not safety guidance.',
                    Actions=[], HiddenTiles=['workflow','chat','chart'], TileOrder=chart_ids, TileSizes=sizes,
                    TileRowStarts=[chart_ids[4],chart_ids[7]])
    order = ','.join(f'({literal(chart_id)}::uuid,{index})' for index, chart_id in enumerate(chart_ids))
    sql.append(f'''INSERT INTO public.build_memories ("TenantId","UserId","ProjectId","Content","Settings")
SELECT {literal(tenant)}, u."Id", {literal(project)}, '',
    ({literal(settings)}::jsonb || jsonb_build_object('Charts',
        (SELECT jsonb_agg(jsonb_build_object('Id',c."Id",'ChartJson',c."Html",
            'Source',c."TableName",'Live',true,'Sql',c."Html"::jsonb->>'sql') ORDER BY o.position)
         FROM public.project_charts c JOIN (VALUES {order}) o(id,position) ON c."Id"=o.id)))::text
FROM public.users u WHERE u."TenantId"={literal(tenant)} ON CONFLICT DO NOTHING;''')
    sql.append('COMMIT;')
    return project, schema, '\n'.join(sql)


def verify(container, tenant, schema):
    counts = dict(line.split('|') for line in psql(container, ' UNION ALL '.join(
        f"SELECT '{table}',count(*) FROM {schema}.{table}" for table in TABLES)).splitlines())
    for _, title, kind, query, series in CHARTS:
        rows = json.loads(psql(container, f'SET search_path TO {schema}; SELECT json_agg(q) FROM ({query}) q;'))
        assert 1 <= len(rows) <= 24, title
        assert all(row['chart_label'] is not None and all(isinstance(row[s], (int, float)) for s in series) for row in rows), title
        if kind in ('number', 'gauge'):
            assert len(rows) == 1 and rows[0]['value'] >= 0, title
        if kind == 'gauge':
            assert rows[0]['value'] <= 100, title
    print(json.dumps({'records': counts, 'verified_chart_queries': len(CHARTS)}, indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apply', action='store_true', help='Create demo data and pin 20 widgets for existing local workspace users')
    parser.add_argument('--verify', action='store_true', help='Read-only checks against an already seeded demo')
    args = parser.parse_args()
    tenant = psql(CONTAINER, 'SELECT "Id" FROM public.tenants WHERE "Slug"=\'default\';') if args.apply or args.verify else str(uuid.UUID(int=0))
    project, schema, sql = seed_sql(tenant, datetime.now(timezone.utc).replace(minute=0, second=0, microsecond=0))
    if args.apply:
        psql(CONTAINER, sql)
    if args.apply or args.verify:
        verify(CONTAINER, tenant, schema)
        print(f'Open http://localhost:7700/project/{project}/dashboard')
    else:
        print(f'{PROJECT_NAME}: 12 sites, 240 assets, 90 days, 518,400 asset readings, 25,920 environmental readings, 20 SQL widgets.')
        print('Preview only. Use --apply to seed the local database, or --verify to check an existing demo.')


if __name__ == '__main__':
    main()
