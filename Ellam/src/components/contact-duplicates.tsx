"use client";

import { useEffect, useState } from "react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type Contact = { id: string; name: string; businessPhone: string; organizationId: string; doNotContact: boolean };
type Result = { items: Contact[]; total: number; pageSize: number };

export function ContactDuplicates() {
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [items, setItems] = useState<Contact[]>([]);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      setLoading(true); setError(""); setItems([]);
      try {
        const params = new URLSearchParams({ page: String(page), pageSize: "20", search: query.trim() });
        const response = await apiFetch(`/api/v1/lists/contacts-duplicate-phone?${params}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (!response.ok) { setError(response.status === 401 ? "برای مشاهده اطلاعات ابتدا وارد حساب شوید." : "دریافت موارد احتمالی تکراری ممکن نشد."); return; }
        const result: Result = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (page > last) { setPage(last); return; }
        setItems(result.items); setTotal(result.total);
      } catch {
        if (!controller.signal.aborted) setError("اتصال به سرور برقرار نشد.");
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    }, 250);
    return () => { window.clearTimeout(timer); controller.abort(); };
  }, [page, query]);

  return <section className="panel table-panel">
    <div className="panel-header"><div><h2>شماره‌های مشترک برای بررسی</h2><p>هر ردیف یک مخاطب است؛ شماره مشترک لزوماً به معنی تکراری‌بودن شخص نیست.</p></div><label className="search-box"><span className="sr-only">جستجوی نام یا شماره</span><input maxLength={150} value={query} onChange={(event) => { setPage(1); setItems([]); setLoading(true); setQuery(event.target.value); }} placeholder="جستجوی نام یا شماره"/></label></div>
    <div className="notice"><p>فقط شماره‌های ذخیره‌شده یکسان، شامل ۷ تا ۱۵ رقم انگلیسی بدون فاصله یا علامت، بررسی می‌شوند. اعتبار شماره بررسی یا شماره‌ها نرمال‌سازی نمی‌شوند؛ فاصله، پیش‌شماره و ارقام فارسی ممکن است مانع شناسایی شوند. ادغام خودکار فعال نیست.</p></div>
    {error && <div className="notice" role="alert">{error}</div>}
    <div className="table-wrap"><table><thead><tr><th>مخاطب</th><th>شماره مشترک</th><th>شناسه کسب‌وکار</th><th>منع تماس کلی</th></tr></thead><tbody>{!loading && !error && items.map((item) => <tr key={item.id}><td>{item.name}</td><td dir="ltr">{item.businessPhone}</td><td>{item.organizationId}</td><td>{item.doNotContact ? "بله" : "ثبت نشده"}</td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !items.length ? <div className="empty-state">شماره مشترکی با این شرایط پیدا نشد.</div> : null}</div>
    {!loading && !error && <Pagination page={page} pageSize={20} total={total} onPageChange={(next) => { setItems([]); setLoading(true); setPage(next); }}/>}
  </section>;
}
