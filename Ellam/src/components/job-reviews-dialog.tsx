"use client";

import { useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";

type Review = { id: string; actorId: string; action: string; statusAtReview: string; occurredAt: string };
type Result = { items: Review[]; total: number; pageSize: number };
const actions: Record<string, string> = { InvestigationStarted: "شروع بررسی", AwaitingProvider: "در انتظار پاسخ ارائه‌دهنده", AwaitingEvidence: "در انتظار مستندات", ClosedWithoutAction: "بستن بررسی بدون اقدام" };
const statuses: Record<string, string> = { Pending: "در انتظار", Leased: "در حال پردازش", Completed: "تکمیل‌شده", DeadLetter: "ناموفق", NeedsReview: "نیازمند بررسی" };

export function JobReviewsDialog({ job, onClose }: { job: { id: string; kind: string; status: string }; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [owner, setOwner] = useState(false);
  const [page, setPage] = useState(1);
  const [version, setVersion] = useState(0);
  const [items, setItems] = useState<Review[]>([]);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [action, setAction] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  useEffect(() => { const node = dialog.current; node?.showModal(); return () => node?.close(); }, []);
  useEffect(() => {
    const controller = new AbortController();
    apiFetch("/api/v1/auth/me", { signal: controller.signal }).then(async (response) => {
      if (!response.ok) return;
      const me: { roles: string[] } = await response.json();
      if (!controller.signal.aborted) setOwner(me.roles.includes("Owner"));
    }).catch(() => {});
    return () => controller.abort();
  }, []);
  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      setLoading(true); setItems([]); setError("");
      try {
        const response = await apiFetch(`/api/v1/jobs/${job.id}/reviews?page=${page}&pageSize=10`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (!response.ok) { setError(response.status === 403 ? "نقش شما مجوز مشاهده سابقه را ندارد." : response.status === 401 ? "نشست منقضی شده است." : "دریافت سابقه ممکن نشد."); return; }
        const result: Result = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (page > last) { setPage(last); return; }
        setItems(result.items); setTotal(result.total);
      } catch { if (!controller.signal.aborted) setError("اتصال به سرور برقرار نشد."); }
      finally { if (!controller.signal.aborted) setLoading(false); }
    }
    void load();
    return () => controller.abort();
  }, [job.id, page, version]);

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || !action || !owner) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const response = await apiFetch(`/api/v1/jobs/${job.id}/reviews`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ action }) });
      if (!response.ok) { setError(response.status === 403 ? "فقط مالک فعال مجاز به ثبت بررسی است." : response.status === 409 ? "وضعیت کار تغییر کرده یا دیگر قابل بررسی نیست؛ فهرست را تازه کنید." : response.status === 401 ? "نشست منقضی شده است." : "ثبت بررسی انجام نشد."); return; }
      setAction(""); setNotice("رویداد بررسی ثبت شد؛ وضعیت کار تغییر نکرد."); setPage(1); setVersion((value) => value + 1);
    } catch { setError("ثبت بررسی ممکن نشد؛ نتیجه درخواست را پیش از تلاش دوباره در سابقه بررسی کنید."); }
    finally { setBusy(false); }
  }

  return <dialog ref={dialog} className="record-dialog" aria-labelledby="job-review-title" onCancel={(event) => { event.preventDefault(); if (!busy) onClose(); }}>
    <div className="dialog-header"><div><h2 id="job-review-title">بررسی کار {job.kind}</h2><p>شناسه: {job.id}</p></div><button type="button" className="icon-button" disabled={busy} onClick={onClose} aria-label="بستن"><X size={20}/></button></div>
    <div className="notice"><p>این رویدادها فقط سابقه بررسی هستند؛ وضعیت صف را تغییر نمی‌دهند و ارسال یا تلاش مجدد انجام نمی‌دهند. بستن بررسی به معنی موفقیت یا شکست قطعی ارسال نیست.</p></div>
    {error && <p className="form-error" role="alert">{error}</p>}{notice && <p role="status">{notice}</p>}
    <h3>سابقه بررسی</h3><div className="table-wrap"><table><thead><tr><th>زمان</th><th>رویداد</th><th>وضعیت هنگام ثبت</th><th>ثبت‌کننده</th></tr></thead><tbody>{!loading && items.map((item) => <tr key={item.id}><td>{new Date(item.occurredAt).toLocaleString("fa-IR")}</td><td>{actions[item.action] ?? item.action}</td><td>{statuses[item.statusAtReview] ?? item.statusAtReview}</td><td>{item.actorId}</td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !items.length && !error ? <div className="empty-state">سابقه‌ای ثبت نشده است.</div> : null}</div>
    {!loading && !error && <Pagination page={page} pageSize={10} total={total} onPageChange={(next) => { setItems([]); setLoading(true); setPage(next); }}/>}
    {owner && ["NeedsReview", "DeadLetter"].includes(job.status) && <form onSubmit={submit}><div className="dialog-fields"><label className="form-field">ثبت رویداد بررسی<select required disabled={busy} value={action} onChange={(event) => setAction(event.target.value)}><option value="">انتخاب کنید</option>{Object.entries(actions).map(([key, label]) => <option key={key} value={key}>{label}</option>)}</select></label></div><div className="dialog-actions"><button type="submit" className="button button-primary" disabled={busy || !action}>{busy ? "در حال ثبت..." : "ثبت رویداد"}</button></div></form>}
    <div className="dialog-actions"><button type="button" className="button button-secondary" disabled={busy} onClick={onClose}>بستن</button></div>
  </dialog>;
}
