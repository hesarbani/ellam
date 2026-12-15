"use client";

import { useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";

type Event = { entityId: string; category: string; action: string; revision: number | null; actorId: string; occurredAt: string; evidence: string | null };
type Page = { items: Event[]; total: number; pageSize: number };
const actions: Record<string, string> = { AccessReviewed: "ثبت بررسی دسترسی", Suspended: "تعلیق منبع", SubmittedForReview: "ارسال کمپین برای بررسی", ReturnedToDraft: "بازگرداندن کمپین به پیش‌نویس", AccountCreated: "ایجاد حساب", PasswordChanged: "تغییر گذرواژه", RoleChanged: "تغییر نقش", AccountDisabled: "غیرفعال‌سازی حساب", AccountEnabled: "فعال‌سازی حساب" };
const categories: Record<string, string> = { Source: "منبع", Campaign: "کمپین", Account: "حساب" };

export function SourceAuditDialog({ source, onClose }: { source: { id: string; name: string }; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [page, setPage] = useState(1);
  const [items, setItems] = useState<Event[]>([]);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  useEffect(() => { const node = dialog.current; node?.showModal(); return () => node?.close(); }, []);
  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      setLoading(true); setItems([]); setError("");
      try {
        const params = new URLSearchParams({ page: String(page), pageSize: "10" });
        const response = await apiFetch(`/api/v1/audit/sources/${source.id}?${params}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (!response.ok) { setError(response.status === 403 ? "فقط مالک، مدیر یا ناظر مجاز به مشاهده ممیزی است." : response.status === 401 ? "نشست شما منقضی شده است." : "دریافت رویدادها ممکن نشد."); return; }
        const result: Page = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (page > last) { setPage(last); return; }
        setItems(result.items); setTotal(result.total);
      } catch { if (!controller.signal.aborted) setError("اتصال به سرور برقرار نشد."); }
      finally { if (!controller.signal.aborted) setLoading(false); }
    }
    void load();
    return () => controller.abort();
  }, [source.id, page]);

  return <dialog ref={dialog} className="record-dialog" aria-labelledby="source-audit-title" onCancel={(event) => { event.preventDefault(); onClose(); }}>
    <div className="dialog-header"><div><h2 id="source-audit-title">تاریخچه بررسی {source.name}</h2><p>شناسه منبع: {source.id}</p></div><button type="button" className="icon-button" onClick={onClose} aria-label="بستن"><X size={20}/></button></div>
    <div className="notice"><p>این فهرست رویدادهای بررسی و تعلیق همین منبع را نشان می‌دهد؛ ممیزی همه عملیات سامانه نیست.</p></div>
    {error && <p className="form-error" role="alert">{error}</p>}
    <div className="table-wrap"><table><thead><tr><th>زمان</th><th>نوع و شناسه</th><th>رویداد</th><th>نسخه</th><th>ثبت‌کننده</th><th>مستندات</th></tr></thead><tbody>{!loading && !error && items.map((item, index) => <tr key={`${item.category}-${item.entityId}-${item.occurredAt}-${index}`}><td>{new Date(item.occurredAt).toLocaleString("fa-IR")}</td><td>{categories[item.category] ?? item.category}<br/><span dir="ltr">{item.entityId}</span></td><td>{actions[item.action] ?? item.action}</td><td>{item.revision?.toLocaleString("fa-IR") ?? "—"}</td><td dir="ltr">{item.actorId}</td><td>{item.evidence || "—"}</td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !items.length ? <div className="empty-state">رویدادی برای این جستجو پیدا نشد.</div> : null}</div>
    {!loading && !error && <Pagination page={page} pageSize={10} total={total} onPageChange={(next) => { setItems([]); setLoading(true); setPage(next); }}/>}
    <div className="dialog-actions"><button type="button" className="button button-secondary" onClick={onClose}>بستن</button></div>
  </dialog>;
}
