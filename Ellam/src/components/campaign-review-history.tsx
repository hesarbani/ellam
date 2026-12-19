"use client";
import { useEffect, useRef, useState } from "react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";

type Snapshot = {allowSmsPreparation?:boolean;messageContent?:string;purpose?:string; draftRevision: number; name: string; product: string; audience: string; goal: string; channel: string; budget: number | null; startsOn: string | null; endsOn: string | null };
type Review = { eventId: string; reviewRevision: number; actorId: string; occurredAt: string; snapshot: Snapshot | null; contentReviewAcknowledged: boolean };
const date = (value: string | null) => value ? new Intl.DateTimeFormat("fa-IR", { dateStyle: "short", timeZone: "UTC" }).format(new Date(`${value}T12:00:00Z`)) : "—";

export function CampaignReviewHistory({ campaignId, reviewRevision, onClose, onAcknowledged }: { campaignId: string; reviewRevision: number | null; onClose: () => void; onAcknowledged: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [page, setPage] = useState(1); const [total, setTotal] = useState(0);
  const [items, setItems] = useState<Review[]>([]); const [loading, setLoading] = useState(true); const [error, setError] = useState("");
  const [canAcknowledge, setCanAcknowledge] = useState(false); const [saving, setSaving] = useState(false);
  useEffect(() => { const node = dialog.current; node?.showModal(); return () => node?.close(); }, []);
  useEffect(() => {
    const controller = new AbortController();
    apiFetch("/api/v1/auth/me", { signal: controller.signal }).then(async (response) => {
      if (!response.ok) return;
      const user: { roles: string[] } = await response.json();
      if (!controller.signal.aborted) setCanAcknowledge(user.roles.includes("Owner") || user.roles.includes("Admin"));
    }).catch(() => {});
    return () => controller.abort();
  }, []);
  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      setLoading(true); setError(""); setItems([]);
      try {
        const response = await apiFetch(`/api/v1/campaigns/${campaignId}/reviews?page=${page}&pageSize=10`, { signal: controller.signal });
        if (!response.ok) throw new Error();
        const result: { items: Review[]; total: number; pageSize: number } = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (page > last) { setPage(last); return; }
        setItems(result.items); setTotal(result.total);
      } catch { if (!controller.signal.aborted) setError("دریافت تاریخچه ممکن نشد؛ دسترسی و اتصال را بررسی کنید."); }
      finally { if (!controller.signal.aborted) setLoading(false); }
    }
    void load(); return () => controller.abort();
  }, [campaignId, page]);
  async function acknowledge(revision: number) {
    if (saving) return;
    setSaving(true); setError("");
    try {
      const response = await apiFetch(`/api/v1/campaigns/${campaignId}/acknowledge-content-review`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ revision }) });
      if (!response.ok) { setError(response.status === 403 ? "نقش شما مجوز ثبت بررسی محتوا را ندارد." : response.status === 409 ? "نسخه یا وضعیت کمپین تغییر کرده است؛ پنجره را ببندید و دوباره بررسی کنید." : "ثبت بررسی محتوا انجام نشد؛ اتصال و نشست را بررسی کنید."); return; }
      onAcknowledged();
    } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setSaving(false); }
  }
  return <dialog ref={dialog} className="record-dialog" aria-labelledby="campaign-history-title" onCancel={(event) => { event.preventDefault(); if (!saving) onClose(); }}>
    <div className="dialog-header"><div><h2 id="campaign-history-title">نسخه‌های ارسال‌شده برای بررسی</h2><p>پیش از تأیید، متن و هدف مجوز را بررسی کنید. تأیید محتوا هیچ پیامی ارسال نمی‌کند.</p></div></div>
    {error && <p className="form-error" role="alert">{error}</p>}
    <div className="table-wrap"><table><thead><tr><th>زمان و ثبت‌کننده</th><th>نسخه</th><th>اطلاعات ثبت‌شده</th></tr></thead><tbody>{items.map((item) => <tr key={item.eventId}><td>{new Date(item.occurredAt).toLocaleString("fa-IR")}<br/><span dir="ltr">{item.actorId}</span></td><td>{item.reviewRevision.toLocaleString("fa-IR")}</td><td>{item.snapshot ? <><strong>{item.snapshot.name}</strong><br/>محصول: {item.snapshot.product || "—"}<br/>مخاطب: {item.snapshot.audience || "—"}<br/>هدف: {item.snapshot.goal || "—"}<br/>کانال: {item.snapshot.channel || "—"}<br/>بودجه: {item.snapshot.budget?.toLocaleString("fa-IR") ?? "—"}<br/>شروع: {date(item.snapshot.startsOn)} · پایان: {date(item.snapshot.endsOn)}<br/>{item.snapshot.allowSmsPreparation?"آماده‌سازی پیامک واقعی با تأیید جداگانه":"آزمون بدون ارسال پیامک"}<br/>هدف مجوز {item.snapshot.purpose || "—"}<p className="max-w-sm whitespace-pre-wrap break-words py-3" dir="auto">{item.snapshot.messageContent||"متن ثبت نشده است."}</p>{item.contentReviewAcknowledged && <><br/><strong>بررسی محتوا ثبت شد.</strong></>}{canAcknowledge && !item.contentReviewAcknowledged && item.reviewRevision === reviewRevision && <><br/><button type="button" className="button button-secondary" disabled={saving} onClick={() => void acknowledge(item.reviewRevision)}>ثبت تأیید فقط محتوای این نسخه</button></>}</> : "جزئیات برای این رویداد قدیمی ثبت نشده است."}</td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && items.length === 0 ? <div className="empty-state">تاریخچه‌ای ثبت نشده است.</div> : null}</div>
    {!loading && !error && <Pagination page={page} pageSize={10} total={total} onPageChange={setPage}/>}
    <div className="dialog-actions"><button type="button" className="button button-secondary" disabled={saving} onClick={onClose}>بستن</button></div>
  </dialog>;
}
