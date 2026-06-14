import sqlite3, os, sys, json

db = os.path.join(os.environ["LOCALAPPDATA"], "AuditorCopilot", "audit.db")
run_id = sys.argv[1] if len(sys.argv) > 1 else None

con = sqlite3.connect(f"file:{db}?mode=ro", uri=True, timeout=10)
con.row_factory = sqlite3.Row
cur = con.cursor()

# table + columns
tbl = cur.execute("SELECT name FROM sqlite_master WHERE type='table'").fetchall()
print("tables:", [t["name"] for t in tbl])
cols = [r[1] for r in cur.execute("PRAGMA table_info(audit_log)").fetchall()]
print("columns:", cols)
print("total rows:", cur.execute("SELECT COUNT(*) c FROM audit_log").fetchone()["c"])

if run_id:
    rows = cur.execute(
        "SELECT seq, entry_type, status, action, old_value, new_value, "
        "substr(reasoning,1,120) reasoning, substr(sql_executed,1,200) sql_executed, "
        "prompt_tokens, completion_tokens, est_cost_usd "
        "FROM audit_log WHERE run_id=? ORDER BY seq", (run_id,)).fetchall()
    print(f"\n=== entries for run {run_id}: {len(rows)} ===")
    for r in rows:
        print(json.dumps({k: r[k] for k in r.keys()}, default=str, ensure_ascii=False))
con.close()
