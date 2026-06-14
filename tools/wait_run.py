import sqlite3, os, sys, json, time
db=os.path.join(os.environ['LOCALAPPDATA'],'AuditorCopilot','audit.db')
run=sys.argv[1]
for _ in range(100):
    try:
        con=sqlite3.connect(f'file:{db}?mode=ro',uri=True,timeout=10); con.row_factory=sqlite3.Row
        term=con.execute("SELECT status,prompt_tokens,completion_tokens,est_cost_usd FROM audit_log WHERE run_id=? AND entry_type='run_terminal'",(run,)).fetchone()
        if term:
            props=con.execute("SELECT action,target_json,old_value,new_value,substr(reasoning,1,140) r,citations_json FROM audit_log WHERE run_id=? AND entry_type='proposal_emitted' ORDER BY seq",(run,)).fetchall()
            print(f"TERMINAL: {term['status']}  tokens={term['prompt_tokens']}+{term['completion_tokens']}  cost=${term['est_cost_usd']}")
            print(f"PROPOSALS: {len(props)}")
            for p in props:
                t=json.loads(p['target_json']); 
                print(f"  - {t.get('Sheet')}!{t.get('Cell')}: {p['old_value']} -> {p['new_value']}  ({p['r']})")
            con.close(); sys.exit(0)
        con.close()
    except Exception as e:
        print("poll err:", e)
    time.sleep(2)
print("TIMEOUT: no terminal entry after 80s")
