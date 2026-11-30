using Microsoft.Data.Sqlite;

namespace BuildingGIS.Infrastructure.Persistence;

/// <summary>
/// Schema migrations per docs/21. Versioned, idempotent, recorded in schema_migrations.
/// SpatiaLite metadata is initialized once for new databases (InitSpatialMetaData),
/// geometry columns are created via AddGeometryColumn so spatial_ref_sys stays consistent.
/// </summary>
public static class DatabaseMigrator
{
    private sealed record Migration(int Version, string Description, string Sql);

    private static readonly Migration[] Migrations =
    {
        new(1, "initial schema", @"
CREATE TABLE IF NOT EXISTS local_users(
  sid TEXT PRIMARY KEY, display_name TEXT NOT NULL,
  roles TEXT NOT NULL DEFAULT '', user_scopes TEXT NOT NULL DEFAULT '',
  branch_ids TEXT NOT NULL DEFAULT '', created_at TEXT NOT NULL);

CREATE TABLE IF NOT EXISTS buildings(
  id TEXT PRIMARY KEY, name TEXT NOT NULL,
  address_raw TEXT, address_normalized TEXT,
  accuracy TEXT NOT NULL DEFAULT 'unknown',
  built_year INTEGER, floors INTEGER, use_type TEXT, verified_at TEXT,
  version INTEGER NOT NULL DEFAULT 1,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));
SELECT AddGeometryColumn('buildings','location',4326,'POINT','XY');
SELECT CreateSpatialIndex('buildings','location');

CREATE TABLE IF NOT EXISTS projects(
  id TEXT PRIMARY KEY, code TEXT NOT NULL, name TEXT NOT NULL,
  branch_id TEXT NOT NULL, status TEXT NOT NULL, assignee TEXT,
  start_date TEXT, end_date TEXT, customer_source_id TEXT,
  version INTEGER NOT NULL DEFAULT 1,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));
CREATE INDEX IF NOT EXISTS ix_projects_branch_status ON projects(branch_id, status);

CREATE TABLE IF NOT EXISTS project_buildings(
  project_id TEXT NOT NULL REFERENCES projects(id),
  building_id TEXT NOT NULL REFERENCES buildings(id),
  allocation_ratio REAL, PRIMARY KEY(project_id, building_id));

CREATE TABLE IF NOT EXISTS parties(
  id TEXT PRIMARY KEY, kind TEXT NOT NULL, name TEXT NOT NULL,
  branch_id TEXT NOT NULL DEFAULT '',
  address_raw TEXT, address_normalized TEXT,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));
SELECT AddGeometryColumn('parties','location',4326,'POINT','XY');
SELECT CreateSpatialIndex('parties','location');

CREATE TABLE IF NOT EXISTS facilities(
  id TEXT PRIMARY KEY, kind TEXT NOT NULL, name TEXT NOT NULL,
  branch_id TEXT, capacity INTEGER,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));
SELECT AddGeometryColumn('facilities','location',4326,'POINT','XY');
SELECT CreateSpatialIndex('facilities','location');

CREATE TABLE IF NOT EXISTS estimates(
  id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES projects(id),
  revision INTEGER NOT NULL, status TEXT NOT NULL,
  amount_yen INTEGER, cost_yen INTEGER, approved_at TEXT,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));

CREATE TABLE IF NOT EXISTS sales_orders(
  id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES projects(id),
  line_key TEXT NOT NULL DEFAULT '', status TEXT NOT NULL,
  amount_yen INTEGER, due_on TEXT, counterparty_id TEXT,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));
CREATE INDEX IF NOT EXISTS ix_orders_due ON sales_orders(due_on);

CREATE TABLE IF NOT EXISTS invoices(
  id TEXT PRIMARY KEY, order_id TEXT REFERENCES sales_orders(id),
  project_id TEXT REFERENCES projects(id),
  customer_id TEXT NOT NULL DEFAULT '', issued_on TEXT,
  status TEXT NOT NULL, amount_yen INTEGER NOT NULL, tax_yen INTEGER NOT NULL DEFAULT 0,
  due_on TEXT, source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));
CREATE INDEX IF NOT EXISTS ix_invoices_due ON invoices(due_on);

CREATE TABLE IF NOT EXISTS payments(
  id TEXT PRIMARY KEY, invoice_id TEXT REFERENCES invoices(id),
  amount_yen INTEGER NOT NULL, received_on TEXT,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));

CREATE TABLE IF NOT EXISTS payment_allocations(
  payment_id TEXT NOT NULL REFERENCES payments(id),
  invoice_id TEXT NOT NULL REFERENCES invoices(id),
  amount_yen INTEGER NOT NULL, PRIMARY KEY(payment_id, invoice_id));

CREATE TABLE IF NOT EXISTS sales_records(
  id TEXT PRIMARY KEY, project_id TEXT REFERENCES projects(id),
  project_source_id TEXT, accounting_date TEXT NOT NULL,
  amount_yen INTEGER NOT NULL, cost_yen INTEGER, reversal_of TEXT,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));
CREATE INDEX IF NOT EXISTS ix_sales_project_date ON sales_records(project_id, accounting_date);

CREATE TABLE IF NOT EXISTS construction_progress(
  id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES projects(id),
  status TEXT NOT NULL, percent INTEGER NOT NULL DEFAULT 0, event_time TEXT,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));

CREATE TABLE IF NOT EXISTS drawings(
  id TEXT PRIMARY KEY, project_id TEXT NOT NULL REFERENCES projects(id),
  name TEXT NOT NULL DEFAULT '', revision INTEGER NOT NULL, approval_status TEXT NOT NULL,
  file_ref TEXT, checksum TEXT, linked_building_id TEXT REFERENCES buildings(id),
  version INTEGER NOT NULL DEFAULT 1,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));

CREATE TABLE IF NOT EXISTS sales_areas(
  id TEXT PRIMARY KEY, name TEXT NOT NULL, branch_id TEXT, assignee TEXT,
  color TEXT, version INTEGER NOT NULL DEFAULT 1,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL);
SELECT AddGeometryColumn('sales_areas','geom',4326,'MULTIPOLYGON','XY');
SELECT CreateSpatialIndex('sales_areas','geom');

CREATE TABLE IF NOT EXISTS administrative_areas(
  id TEXT PRIMARY KEY, name TEXT NOT NULL, kind TEXT NOT NULL,
  source_system TEXT NOT NULL DEFAULT 'local', source_id TEXT,
  updated_at TEXT NOT NULL,
  UNIQUE(source_system, source_id));
SELECT AddGeometryColumn('administrative_areas','geom',4326,'MULTIPOLYGON','XY');
SELECT CreateSpatialIndex('administrative_areas','geom');

CREATE TABLE IF NOT EXISTS saved_views(
  id TEXT PRIMARY KEY, owner_id TEXT NOT NULL,
  filter_json TEXT NOT NULL, version INTEGER NOT NULL DEFAULT 1,
  updated_at TEXT NOT NULL);

CREATE TABLE IF NOT EXISTS annotations(
  id TEXT PRIMARY KEY, owner_id TEXT NOT NULL, target_kind TEXT, target_id TEXT,
  note TEXT NOT NULL, lon REAL, lat REAL, version INTEGER NOT NULL DEFAULT 1,
  updated_at TEXT NOT NULL);

CREATE TABLE IF NOT EXISTS layers(
  id TEXT PRIMARY KEY, name TEXT NOT NULL, kind TEXT NOT NULL,
  visible INTEGER NOT NULL DEFAULT 1, opacity REAL NOT NULL DEFAULT 1,
  source TEXT, license_note TEXT, sort_order INTEGER NOT NULL DEFAULT 0);

CREATE TABLE IF NOT EXISTS edit_history(
  id TEXT PRIMARY KEY, resource_type TEXT NOT NULL, resource_id TEXT NOT NULL,
  actor TEXT NOT NULL, action TEXT NOT NULL, detail_json TEXT,
  event_at TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS ix_edit_history_res ON edit_history(resource_type, resource_id);

CREATE TABLE IF NOT EXISTS audit_events(
  id TEXT PRIMARY KEY, actor TEXT NOT NULL, action TEXT NOT NULL,
  resource_id TEXT, scope TEXT, result TEXT NOT NULL,
  correlation_id TEXT, event_at TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS ix_audit_time ON audit_events(event_at);

CREATE TABLE IF NOT EXISTS sync_runs(
  id TEXT PRIMARY KEY, source_system TEXT NOT NULL,
  started_at TEXT NOT NULL, finished_at TEXT,
  status TEXT NOT NULL, applied INTEGER NOT NULL DEFAULT 0, error_code TEXT);

CREATE TABLE IF NOT EXISTS sync_checkpoints(
  source_system TEXT PRIMARY KEY, cursor TEXT NOT NULL DEFAULT '',
  last_success_at TEXT, last_status TEXT, applied INTEGER NOT NULL DEFAULT 0,
  error_code TEXT);

CREATE TABLE IF NOT EXISTS import_validations(
  id TEXT PRIMARY KEY, file_hash TEXT NOT NULL, mapping TEXT NOT NULL,
  status TEXT NOT NULL, rows_json TEXT NOT NULL, created_at TEXT NOT NULL,
  idempotency_key TEXT NOT NULL DEFAULT '');

CREATE TABLE IF NOT EXISTS import_jobs(
  id TEXT PRIMARY KEY, validation_id TEXT NOT NULL,
  status TEXT NOT NULL, applied INTEGER NOT NULL DEFAULT 0, quarantined INTEGER NOT NULL DEFAULT 0,
  idempotency_key TEXT NOT NULL, file_hash TEXT NOT NULL, created_at TEXT NOT NULL,
  UNIQUE(idempotency_key));

CREATE TABLE IF NOT EXISTS settings(
  key TEXT PRIMARY KEY, value TEXT NOT NULL, updated_at TEXT NOT NULL);
"),
    };

    public static async Task MigrateAsync(SqliteConnectionFactory factory, CancellationToken ct)
    {
        var init = await factory.InitializeAsync(ct).ConfigureAwait(false);
        if (!init.IsSuccess) throw new InvalidOperationException(init.Error!.SafeMessage);

        await using var handle = await factory.OpenReadAsync(ct).ConfigureAwait(false);
        var conn = (Microsoft.Data.Sqlite.SqliteConnection)handle.Connection;

        // Spatial metadata for new DBs (spatial_ref_sys etc.). Idempotent.
        if (factory.SpatialiteStatus == SpatialiteStatus.Loaded)
        {
            using var c = conn.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='spatial_ref_sys'";
            var hasMeta = Convert.ToInt64(c.ExecuteScalar()) > 0;
            if (!hasMeta)
            {
                c.CommandText = "SELECT InitSpatialMetaData(1)";
                c.CommandTimeout = 120;
                c.ExecuteNonQuery();
            }
        }

        using (var c = conn.CreateCommand())
        {
            c.CommandText = "CREATE TABLE IF NOT EXISTS schema_migrations(version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL, description TEXT NOT NULL)";
            c.ExecuteNonQuery();
        }

        var applied = new HashSet<int>();
        using (var c = conn.CreateCommand())
        {
            c.CommandText = "SELECT version FROM schema_migrations";
            using var r = c.ExecuteReader();
            while (r.Read()) applied.Add(r.GetInt32(0));
        }

        foreach (var m in Migrations.OrderBy(x => x.Version))
        {
            if (applied.Contains(m.Version)) continue;
            using (var tx = conn.BeginTransaction())
            {
                using var c = conn.CreateCommand();
                c.Transaction = tx;
                c.CommandTimeout = 120;
                c.CommandText = m.Sql;
                c.ExecuteNonQuery();
                c.CommandText = "INSERT INTO schema_migrations(version, applied_at, description) VALUES($v,$t,$d)";
                c.Parameters.AddWithValue("$v", m.Version);
                c.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
                c.Parameters.AddWithValue("$d", m.Description);
                c.ExecuteNonQuery();
                tx.Commit();
            }
        }
    }
}
