CREATE TABLE short_url (
    code        TEXT PRIMARY KEY,
    url         TEXT NOT NULL,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- click is UNLOGGED: analytics, no crash durability needed; bypasses WAL for
-- ~3-4x write throughput on the 0.5 vCPU postgres budget.
CREATE UNLOGGED TABLE click (
    code          TEXT NOT NULL,
    referer_host  TEXT,
    ts            TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_click_code ON click (code);
CREATE INDEX idx_click_code_ts ON click (code, ts DESC);
