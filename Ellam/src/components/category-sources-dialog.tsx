"use client";

import { useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type Evidence = { name: string; sourceName: string; categoryUrl: string | null; evidenceUrl: string | null; observedAt: string };

export function CategorySourcesDialog({ category, onClose }: { category: { id: string; name: string }; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [items, setItems] = useState<Evidence[]>([]);
  const [page, setPage] = useState(1);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  useEffect(() => { const node = dialog.current; node?.showModal(); return () => node?.close(); }, []);
  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      try {
        const params = new URLSearchParams({ page: String(page), pageSize: "20" });
        const response = await apiFetch(`/api/v1/business-categories/${category.id}/sources?${params}`, { signal: controller.signal });
        if (!response.ok) throw new Error();
        const result: { items: Evidence[]; totalCount: number } = await response.json();
        if (controller.signal.aborted) return;
        setItems(result.items); setTotal(result.totalCount); setError("");
      } catch { if (!controller.signal.aborted) setError("دریافت منشأ دسته ممکن نشد؛ اتصال و سطح دسترسی را بررسی کنید."); }
      finally { if (!controller.signal.aborted) setLoading(false); }
    }
    void load();
    return () => controller.abort();
  }, [category.id, page]);
  return <dialog ref={dialog} className="record-dialog" aria-labelledby="category-sources-title" onCancel={(event) => { event.preventDefault(); onClose(); }}>
    <div className="dialog-header"><div><h2 id="category-sources-title">منابع دسته {category.name}</h2><p>عنوان و نشانی مشاهده‌شده در سایت منبع</p></div><button type="button" className="icon-button" onClick={onClose} aria-label="بستن"><X size={20}/></button></div>
    {error && <p className="form-error" role="alert">{error}</p>}
    <div className="table-wrap"><table><thead><tr><th>منبع</th><th>عنوان در منبع</th><th>نشانی دسته</th><th>صفحه شاهد</th><th>زمان مشاهده</th></tr></thead><tbody>{items.map((item, index) => <tr key={`${item.sourceName}-${item.evidenceUrl}-${index}`}><td>{item.sourceName}</td><td>{item.name}</td><td dir="ltr">{item.categoryUrl || "—"}</td><td dir="ltr">{item.evidenceUrl || "—"}</td><td>{new Date(item.observedAt).toLocaleString("fa-IR")}</td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !items.length ? <div className="empty-state">منشأ ثبت‌شده‌ای وجود ندارد.</div> : null}</div>
    {!loading && !error && <Pagination page={page} pageSize={20} total={total} onPageChange={(next) => { setLoading(true); setItems([]); setPage(next); }}/>}<div className="dialog-actions"><button type="button" className="button button-secondary" onClick={onClose}>بستن</button></div>
  </dialog>;
}
