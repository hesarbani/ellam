# Interactive Divar browser session

This is a Windows interactive-desktop login primitive, not a crawler. The
service account must have an interactive desktop; a normal Session 0 Windows
service cannot show the window. Never collect OTPs, cookies or passwords in
Ellam logs. The OS account and its LocalAppData hold the browser profile;
restrict that account and secure backups accordingly.

From this directory create a dedicated environment and install Playwright.
The session uses Microsoft Edge installed on the Windows host, so the
Playwright-managed Chromium download is not required:

```powershell
python -m venv .venv-browser
.\.venv-browser\Scripts\python.exe -m pip install -r requirements-browser.txt
```

Start
`python -m ellam_agents.browser_session login --source-id <UUID> --origin https://divar.ir`
with `agents` as its working directory. It emits newline-delimited JSON
`open`, `closed`, or `failed` plus a non-sensitive error code. `open` means
only that the page opened, not that sign-in succeeded. Write `close` followed
by a newline to stdin and flush to close the browser. The parent must supervise
the process tree, limit its lifetime and wait for exit. Do not copy profiles.

Only HTTPS requests to divar.ir and subdomains are routed; third-party assets,
service workers and WebSockets are blocked. A short-lived authenticated
loopback CONNECT proxy resolves each destination, validates every address as
public and connects to a validated numeric IP. Chromium is configured to proxy
loopback and disable QUIC and non-proxied WebRTC UDP. The proxy is covered by
offline tests. On 2026-12-03 an anonymous headless Edge session successfully
opened the public Divar home page through this proxy with HTTP 200; no account,
saved cookies, contact details or saved profile were used in that check.
Host firewall and operating-system egress controls remain necessary defense in
depth because browser routing and command-line flags are not an OS sandbox.
No crawler has been wired to this session or tested against a real account.

For a restricted, non-persisting single-ad preview, use `fetch --source-id
<UUID> --origin https://divar.ir --url <AD_URL>`. The browser profile must
already exist and the interactive login window must be closed. The URL must
be a Divar `/v/.../<id>` URL with no query or fragment. The default result
contains only the title and visible `tel:` links within `main`; it does not
press the contact button, establish whether a user is logged in, or save a
record. Its `auth_status` remains `unknown`.

Only when the user explicitly requests it, add `--reveal-contact` to click one
matching visible contact button. The response is accepted only from the
matching ad's contact endpoint, and only explicit CALL_PHONE widgets are
returned. This action and successful number retrieval are not tested with an
authenticated account. Treat stdout as potentially sensitive and never log it.
The parent must enforce a timeout and terminate and reap the process tree.

Run offline checks with `python -m unittest discover -s tests -p test_browser_session.py -v`.
Also run `python -m unittest discover -s tests -p test_browser_proxy.py -v`.
The optional anonymous live check is `python -c "import runpy; runpy.run_path('tests/browser_public_smoke.py', run_name='__main__')"`.
