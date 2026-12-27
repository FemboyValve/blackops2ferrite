# Whether a t6mp function registers dvars (itself or through callees within a few levels), from one-level probes run
# in parallel worker processes (probe_worker.py) that are restarted when unicorn crashes. Results are cached.
import os
import pickle
import queue
import subprocess
import sys
import threading

HERE = os.path.dirname(os.path.abspath(__file__))


class Prober:
    def __init__(self, t6mp_path, cache_dir, workers=8):
        self.t6mp_path = t6mp_path
        self.cache = os.path.join(cache_dir, 'probes.pkl')
        self.workers = workers
        try:
            self.level1 = pickle.load(open(self.cache, 'rb'))
        except Exception:
            self.level1 = {}

    def _spawn(self):
        return subprocess.Popen([sys.executable, '-u', os.path.join(HERE, 'probe_worker.py'), self.t6mp_path],
                                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)

    def run(self, addrs):
        todo = queue.Queue()
        for a in addrs:
            if a not in self.level1:
                todo.put(a)
        if todo.empty():
            return
        lock = threading.Lock()

        def work():
            p = self._spawn()
            while True:
                try:
                    a = todo.get_nowait()
                except queue.Empty:
                    break
                try:
                    p.stdin.write('%x\n' % a)
                    p.stdin.flush()
                    line = p.stdout.readline()
                except Exception:
                    line = ''
                if not line:
                    with lock:
                        self.level1[a] = ('crash', 0, [])
                    p.kill()
                    p = self._spawn()
                    continue
                parts = line.rstrip('\n').split(' ')
                cs = parts[2] if len(parts) > 2 else ''
                with lock:
                    self.level1[a] = ('ok', int(parts[1]), [int(c, 16) for c in cs.split(',') if c])
            p.stdin.close()
            p.kill()
        ts = [threading.Thread(target=work) for _ in range(self.workers)]
        for t in ts:
            t.start()
        for t in ts:
            t.join()
        pickle.dump(self.level1, open(self.cache, 'wb'))

    def registers(self, roots, maxdepth=3):
        """{address: bool} for roots."""
        frontier = set(roots)
        seen = set(roots)
        for d in range(maxdepth + 1):
            self.run(frontier)
            nxt = set()
            for a in frontier:
                _, n, cs = self.level1[a]
                if n == 0 and d < maxdepth:
                    for c in cs:
                        if c not in seen:
                            seen.add(c)
                            nxt.add(c)
            frontier = nxt
            if not frontier:
                break
        memo = {}

        def reg(a, path=()):
            if a in memo:
                return memo[a]
            if a in path or a not in self.level1:
                return False
            _, n, cs = self.level1[a]
            r = n > 0 or any(reg(c, path + (a,)) for c in cs)
            memo[a] = r
            return r
        return {a: reg(a) for a in roots}
