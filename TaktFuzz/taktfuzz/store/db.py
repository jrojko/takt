"""SQLite state of TaktFuzz: runs, queue of batches, findings, coverage, infrastructure events, samples.

Only the main thread of the daemon writes. Every change is one transaction, so a crash loses at most the batches
that were running; they go back to the queue on the next start.
"""
import json
import sqlite3
import time
from pathlib import Path

SCHEMA = """
CREATE TABLE IF NOT EXISTS runs (
    id INTEGER PRIMARY KEY, started REAL, seed INTEGER, config TEXT, takt TEXT, takt_sha TEXT,
    taktfuzz_rev TEXT, next_index INTEGER DEFAULT 0, state TEXT DEFAULT 'running', finished REAL);
CREATE TABLE IF NOT EXISTS batches (
    id INTEGER PRIMARY KEY, run_id INTEGER, parent_id INTEGER, kind TEXT, seed INTEGER, idx INTEGER,
    state TEXT, attempts INTEGER DEFAULT 0, data TEXT, expected TEXT, cases INTEGER, stmts INTEGER,
    outcome TEXT, phase TEXT, message TEXT, timings TEXT, compared INTEGER, mismatches INTEGER,
    queued REAL, started REAL, finished REAL, worker INTEGER, optimization TEXT);
CREATE INDEX IF NOT EXISTS batches_queue ON batches(run_id, state, kind);
CREATE TABLE IF NOT EXISTS findings (
    id INTEGER PRIMARY KEY, run_id INTEGER, batch_id INTEGER, kind TEXT, grp TEXT, dir TEXT, created REAL,
    message TEXT);
CREATE TABLE IF NOT EXISTS coverage (
    run_id INTEGER, feature TEXT, structural INTEGER DEFAULT 0, dynamic INTEGER DEFAULT 0,
    observable INTEGER DEFAULT 0, l4_observable INTEGER DEFAULT 0, PRIMARY KEY (run_id, feature));
CREATE TABLE IF NOT EXISTS infra (id INTEGER PRIMARY KEY, run_id INTEGER, time REAL, kind TEXT, message TEXT);
CREATE TABLE IF NOT EXISTS samples (run_id INTEGER, time REAL, data TEXT);
CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT);
CREATE TABLE IF NOT EXISTS minimized (finding TEXT, kind TEXT, time REAL, stats TEXT);
CREATE TABLE IF NOT EXISTS l1 (run_id INTEGER, mode TEXT, grp TEXT, n INTEGER, PRIMARY KEY (run_id, grp));
CREATE TABLE IF NOT EXISTS known (run_id INTEGER, batch_id INTEGER, issue TEXT, outcome TEXT, phase TEXT, time REAL);
CREATE TABLE IF NOT EXISTS mutation_campaigns (id INTEGER PRIMARY KEY, started REAL, config TEXT);
CREATE TABLE IF NOT EXISTS mutation (
    campaign INTEGER, mutant TEXT, phase TEXT, killed INTEGER, level TEXT, seconds REAL, batches INTEGER, detail TEXT,
    run_id INTEGER, time REAL, PRIMARY KEY (campaign, mutant, phase));
"""


class Store:
    def __init__(self, path: Path):
        path.parent.mkdir(parents=True, exist_ok=True)
        self.db = sqlite3.connect(str(path), timeout=30)
        self.db.row_factory = sqlite3.Row
        self.db.execute("PRAGMA journal_mode=WAL")
        self.db.executescript(SCHEMA)
        if "optimization" not in {r["name"] for r in self.db.execute("PRAGMA table_info(batches)")}:
            self.db.execute("ALTER TABLE batches ADD COLUMN optimization TEXT")   # stores from before O13
        self.db.commit()

    def q(self, sql, *args):
        return self.db.execute(sql, args).fetchall()

    def one(self, sql, *args):
        return self.db.execute(sql, args).fetchone()

    def tx(self, sql, *args):
        with self.db:
            return self.db.execute(sql, args).lastrowid

    # --- meta

    def meta(self, key, default=None):
        r = self.one("SELECT value FROM meta WHERE key=?", key)
        return json.loads(r["value"]) if r else default

    def set_meta(self, key, value):
        self.tx("INSERT OR REPLACE INTO meta(key, value) VALUES (?, ?)", key, json.dumps(value))

    # --- runs

    def new_run(self, seed, config, takt, takt_sha, rev):
        return self.tx("INSERT INTO runs(started, seed, config, takt, takt_sha, taktfuzz_rev) VALUES (?,?,?,?,?,?)",
                       time.time(), seed, json.dumps(config), str(takt), takt_sha, rev)

    def run(self, run_id):
        return self.one("SELECT * FROM runs WHERE id=?", run_id)

    def last_run(self):
        return self.one("SELECT * FROM runs ORDER BY id DESC LIMIT 1")

    def take_index(self, run_id):
        with self.db:
            r = self.db.execute("SELECT next_index FROM runs WHERE id=?", (run_id,)).fetchone()["next_index"]
            self.db.execute("UPDATE runs SET next_index=? WHERE id=?", (r + 1, run_id))
        return r

    # --- batches

    def enqueue(self, run_id, kind, data, expected, cases, stmts, seed=None, idx=None, parent=None):
        return self.tx("INSERT INTO batches(run_id, parent_id, kind, seed, idx, state, data, expected, cases, stmts, queued)"
                       " VALUES (?,?,?,?,?,'queued',?,?,?,?,?)", run_id, parent, kind, seed, idx, json.dumps(data),
                       json.dumps(expected), cases, stmts, time.time())

    def requeue_running(self, run_id):
        with self.db:
            return self.db.execute("UPDATE batches SET state='queued', started=NULL WHERE run_id=? AND state='running'",
                                   (run_id,)).rowcount

    def next_queued(self, run_id, kinds):
        for kind in kinds:
            r = self.one("SELECT * FROM batches WHERE run_id=? AND state='queued' AND kind=? ORDER BY id LIMIT 1",
                         run_id, kind)
            if r:
                return r
        return None

    def start(self, batch_id, worker):
        self.tx("UPDATE batches SET state='running', started=?, worker=?, attempts=attempts+1 WHERE id=?",
                time.time(), worker, batch_id)

    def finish(self, batch_id, state, outcome, phase, message, timings, compared=None, mismatches=None):
        self.tx("UPDATE batches SET state=?, outcome=?, phase=?, message=?, timings=?, compared=?, mismatches=?,"
                " finished=? WHERE id=?", state, outcome, phase, message[:4000], json.dumps(timings), compared,
                mismatches, time.time(), batch_id)

    def requeue(self, batch_id, outcome, message):
        self.tx("UPDATE batches SET state='queued', outcome=?, message=? WHERE id=?", outcome, message[:4000], batch_id)

    def set_optimization(self, batch_id, counts):
        """O13 report of the batch's build ({"pass/rule": count}); a retried build overwrites it."""
        self.tx("UPDATE batches SET optimization=? WHERE id=?", json.dumps(counts), batch_id)

    def optimization_coverage(self, run_id):
        """(programs with a report, {"pass/rule": [programs that applied it, applications]}) over generated
        batches; rules in the order of the reports, zeros included."""
        programs, rules = 0, {}
        for r in self.q("SELECT optimization FROM batches WHERE run_id=? AND kind='gen' AND optimization IS NOT NULL",
                        run_id):
            programs += 1
            for rule, n in json.loads(r["optimization"]).items():
                c = rules.setdefault(rule, [0, 0])
                c[0] += n > 0
                c[1] += n
        return programs, rules

    def batch(self, batch_id):
        return self.one("SELECT * FROM batches WHERE id=?", batch_id)

    # --- findings, coverage, infra

    def add_finding(self, run_id, batch_id, kind, grp, directory, message):
        return self.tx("INSERT INTO findings(run_id, batch_id, kind, grp, dir, created, message) VALUES (?,?,?,?,?,?,?)",
                       run_id, batch_id, kind, grp, str(directory), time.time(), message[:4000])

    def add_coverage(self, run_id, cov, l4=False):
        with self.db:
            for name, column in (("structural", cov.structural), ("dynamic", cov.dynamic), ("observable", cov.observable)):
                target = "l4_observable" if l4 and name == "observable" else name
                for feature, n in column.items():
                    self.db.execute(f"INSERT INTO coverage(run_id, feature, {target}) VALUES (?,?,?) ON CONFLICT"
                                    f"(run_id, feature) DO UPDATE SET {target}={target}+excluded.{target}",
                                    (run_id, feature, n))

    def add_infra(self, run_id, kind, message):
        self.tx("INSERT INTO infra(run_id, time, kind, message) VALUES (?,?,?,?)", run_id, time.time(), kind, message[:4000])

    def add_known(self, run_id, batch_id, issue, outcome, phase):
        self.tx("INSERT INTO known(run_id, batch_id, issue, outcome, phase, time) VALUES (?,?,?,?,?,?)", run_id,
                batch_id, issue, outcome, phase, time.time())

    def add_minimized(self, finding, kind, stats):
        self.tx("INSERT INTO minimized(finding, kind, time, stats) VALUES (?,?,?,?)", finding, kind, time.time(),
                json.dumps(stats))

    def add_l1(self, run_id, mode, grp, n):
        self.tx("INSERT INTO l1(run_id, mode, grp, n) VALUES (?,?,?,?) ON CONFLICT(run_id, grp) DO UPDATE SET "
                "n = n + excluded.n", run_id, mode, grp, n)

    def add_sample(self, run_id, data):
        self.tx("INSERT INTO samples(run_id, time, data) VALUES (?,?,?)", run_id, time.time(), json.dumps(data))
