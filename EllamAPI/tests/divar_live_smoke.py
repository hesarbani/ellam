"""Limited read-only smoke test of the existing continuous browser session.

No contact reveal, persistence, tokens, page content, or advertisement IDs
are emitted. The worker's profile lock and shared network budget remain active.
"""
import json
import subprocess
import sys

source_id, listing = sys.argv[1:3]
worker = subprocess.Popen(
    [sys.executable, '-m', 'ellam_agents.divar_continuous_worker', '--source-id', source_id],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
    text=True, encoding='utf-8', bufsize=1,
)

def receive():
    return json.loads(worker.stdout.readline())

def request(value):
    worker.stdin.write(json.dumps(value) + '\n')
    worker.stdin.flush()
    return receive()

try:
    ready = receive()
    if ready.get('status') != 'ready':
        print(json.dumps({'stage': 'startup', 'status': ready.get('status'), 'error_code': ready.get('error_code')}))
        sys.exit(1)
    result = request({'op': 'listing', 'url': listing})
    ads = result.get('links', {}).get('advertisements', [])
    print(json.dumps({'stage': 'listing', 'status': result.get('status'), 'error_code': result.get('error_code'), 'ad_count': len(ads)}))
    if result.get('status') == 'completed' and ads:
        check = request({'op': 'preflight', 'url': ads[0]})
        print(json.dumps({'stage': 'preflight', 'status': check.get('status'), 'visible': check.get('visible'), 'error_code': check.get('error_code')}))
        if check.get('status') == 'completed' and check.get('visible'):
            ad = request({'op': 'ad', 'url': ads[0], 'reveal_contact': False})
            print(json.dumps({'stage': 'ad', 'status': ad.get('status'), 'error_code': ad.get('error_code')}))
            if ad.get('status') == 'completed':
                back = request({'op': 'return', 'url': listing})
                print(json.dumps({'stage': 'return', 'status': back.get('status'), 'error_code': back.get('error_code')}))
    if worker.poll() is None and result.get('error_code') not in {
        'BROWSER_SHARED_BUDGET_EXHAUSTED', 'BROWSER_REQUEST_BUDGET_EXHAUSTED',
        'BROWSER_ACCESS_CHALLENGE', 'BROWSER_AUTH_REQUIRED',
        'BROWSER_ACCESS_DENIED', 'BROWSER_RATE_LIMITED',
    }:
        request({'op': 'close'})
finally:
    try:
        worker.wait(timeout=15)
    except subprocess.TimeoutExpired:
        worker.kill()
        worker.wait()
