"use client";

import { useEffect, useState } from "react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type Candidate = { id: string; name: string; city: string; sourceUrl: string; revision: number; sharedPhones: string[] };
type CandidatePage = { items: Candidate[]; total: number; page: number; pageSize: number; sourceRevision: number };

export function OrganizationDuplicateCandidates({ id, refreshVersion }: { id: string; refreshVersion: number }) {
  const [open, setOpen] = useState(false);
  const [page, setPage] = useState(1);
  const [result, setResult] = useState<CandidatePage | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState("");
  async function mergeInto(candidate: Candidate) {
    if (!result || busy) return;
    if (!window.confirm(`اطلاعات و ارتباط‌های رکورد فعلی در کسب‌وکار «${candidate.name}» ادغام می‌شوند و رکورد فعلی بایگانی می‌شود. شماره مشترک به‌تنهایی اثبات تکراری‌بودن نیست؛ ادامه می‌دهید؟`)) return;
    const confirmation = window.prompt("برای تأیید نهایی عبارت «ادغام کسب‌وکارها» را وارد کنید.");
    if (confirmation !== "ادغام کسب‌وکارها") return;
    setBusy(true); setError(""); setNotice("");
    try {
      const response = await apiFetch(`/api/v1/organizations/${encodeURIComponent(id)}/merge`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ keepOrganizationId: candidate.id, keepRevision: candidate.revision, mergeRevision: result.sourceRevision, confirmation }) });
      if (response.status === 403) throw new Error("این کار فقط برای مدیر یا مالک مجاز است.");
      if (response.status === 409) throw new Error("اطلاعات هم‌زمان تغییر کرده؛ فهرست را تازه و دوباره بررسی کنید.");
      if (!response.ok) throw new Error("ادغام انجام نشد؛ اطلاعات را دوباره بررسی کنید.");
      setNotice("ادغام انجام شد. سوابق مخاطب، فرصت، شماره و منشأ محفوظ ماند."); setPage(1); setResult(null);
    } catch (reason) { setError(reason instanceof Error ? reason.message : "ارتباط با سرور برقرار نشد."); }
    finally { setBusy(false); }
  }
  useEffect(() => {
    if (!open) return;
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await apiFetch(`/api/v1/organizations/${encodeURIComponent(id)}/duplicate-candidates?page=${page}&pageSize=10`, { signal: controller.signal });
        if (!response.ok) throw new Error();
        const data = await response.json() as CandidatePage;
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(data.total / data.pageSize));
        if (page > last) { setPage(last); return; }
        setResult(data); setError("");
      } catch { if (!controller.signal.aborted) { setResult(null); setError("دریافت کسب‌وکارهای دارای شماره مشترک ممکن نشد."); } }
    })();
    return () => controller.abort();
  }, [id, open, page, refreshVersion]);
  return <section className="dialog-fields" style={{ display: "block" }}>
    <button type="button" className="button button-secondary" aria-expanded={open} onClick={() => setOpen(value => !value)}>{open ? "پنهان کردن موارد مشابه" : "بررسی کسب‌وکارهای دارای شماره مشترک"}</button>
    {open && <><p>شماره مشترک به‌تنهایی نشانه تکراری‌بودن نیست؛ نام، شهر و صفحه منبع را بررسی کنید.</p>
      {error && <p role="alert">{error}</p>}{notice && <p role="status">{notice}</p>}{!result ? <p role="status">در حال دریافت...</p> : result.items.length === 0 ? <p>موردی با شماره یکسان پیدا نشد.</p> : <>
        <div className="table-wrap"><table><thead><tr><th>کسب‌وکار</th><th>شهر</th><th>شماره مشترک</th><th>صفحه منبع</th><th>اقدام مدیریتی</th></tr></thead><tbody>{result.items.map(item => <tr key={item.id}><td>{item.name}</td><td>{item.city || "ثبت نشده"}</td><td dir="ltr">{item.sharedPhones.join("، ")}</td><td dir="ltr" style={{ overflowWrap: "anywhere" }}>{item.sourceUrl || "ثبت نشده"}</td><td><button type="button" className="button button-secondary" disabled={busy} onClick={() => void mergeInto(item)}>ادغام در این کسب‌وکار</button></td></tr>)}</tbody></table></div>
        <Pagination page={result.page} pageSize={result.pageSize} total={result.total} onPageChange={next => { setResult(null); setPage(next); }}/>
      </>}
    </>}
  </section>;
}
