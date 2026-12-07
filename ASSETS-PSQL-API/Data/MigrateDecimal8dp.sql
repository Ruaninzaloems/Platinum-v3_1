-- ============================================================
-- Migration: Raise asset monetary precision to NUMERIC(28,8)
-- across all asset sub-system tables.
-- Restricted to Asset module tables only (Asset%, AssetConfig%,
-- Const_Asset%) — does not touch SCM, Finance, Payroll, Section129,
-- or any other module tables in the shared database.
-- This script is idempotent: columns already at (28,8) are skipped.
-- Catches both (18,2) fresh databases and (18,8) partially-migrated databases.
-- Preserves non-monetary ratio columns (e.g. NUMERIC(18,4)) untouched.
-- ============================================================
DO $$
DECLARE
    v_col RECORD;
BEGIN
    FOR v_col IN
        SELECT table_name, column_name
        FROM information_schema.columns
        WHERE table_schema = 'public'
          AND data_type IN ('numeric', 'decimal')
          AND numeric_precision = 18
          AND numeric_scale IN (2, 8)  -- legacy monetary states only; preserves (18,4) ratio cols
          AND (table_name LIKE 'Asset%'
            OR table_name LIKE 'AssetConfig%'
            OR table_name LIKE 'Const_Asset%')  -- Asset module tables only
        ORDER BY table_name, column_name
    LOOP
        EXECUTE format(
            'ALTER TABLE %I ALTER COLUMN %I TYPE NUMERIC(28,8)',
            v_col.table_name, v_col.column_name
        );
        RAISE NOTICE 'Altered %.% → NUMERIC(28,8)', v_col.table_name, v_col.column_name;
    END LOOP;
END $$;
