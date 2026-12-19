"use client";
import { audienceLabel } from "@/config/navigation";

import { useEffect, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";
import { ContactDuplicates } from "@/components/contact-duplicates";

type Contact = { id: string; name: string; businessPhone: string; position: string; doNotContact: boolean };
type Result = { items: Contact[]; total: number; pageSize: number };

export function ContactQualityPage() {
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
        const response = await apiFetch(`/api/v1/lists/contacts-incomplete?${params}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (!response.ok) {
          setError(response.status === 401 ? "برای مشاهده اطلاعات ابتدا وارد حساب شوید." : "دریافت اطلاعات ممکن نشد.");
          return;
        }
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

  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / {audienceLabel} / کیفیت اطلاعات</div>
    <div className="page-heading"><div><h1>بررسی اطلاعات مخاطبان</h1><p>مخاطبانی که شماره تماس آن‌ها ثبت نشده است.</p></div></div>
    <div className="notice"><p>نداشتن سمت به‌تنهایی خطا نیست. منع تماس در این فهرست فقط خواندنی است و نبود آن به معنی رضایت تماس نیست. موارد دارای شماره مشترک جداگانه برای بازبینی انسانی نمایش داده می‌شوند.</p></div>
    {error && <div className="notice" role="alert">{error}</div>}
    <section className="panel table-panel">
      <div className="panel-header"><h2>فاقد شماره تماس</h2><label className="search-box"><span className="sr-only">جستجوی مخاطب</span><input maxLength={150} value={query} onChange={(event) => { setPage(1); setItems([]); setLoading(true); setQuery(event.target.value); }} placeholder="جستجوی مخاطب"/></label></div>
      <div className="table-wrap"><table><thead><tr><th>مخاطب</th><th>شماره تماس</th><th>سمت</th><th>منع تماس</th></tr></thead>
        <tbody>{!loading && !error && items.map((item) => <tr key={item.id}><td>{item.name}</td><td>{item.businessPhone.trim() ? "ثبت شده" : "ثبت نشده"}</td><td>{item.position.trim() ? "ثبت شده" : "ثبت نشده"}</td><td>{item.doNotContact ? "بله" : "ثبت نشده"}</td></tr>)}</tbody>
      </table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !items.length ? <div className="empty-state">مخاطبی فاقد شماره تماس پیدا نشد.</div> : null}</div>
      {!loading && !error && <Pagination page={page} pageSize={20} total={total} onPageChange={(next) => { setItems([]); setLoading(true); setPage(next); }}/>}
    </section>
    <ContactDuplicates/>
    <p><Link className="text-link" href="/contacts/people">رفتن به فهرست مخاطبان برای بررسی</Link></p>
  </main>;
}
