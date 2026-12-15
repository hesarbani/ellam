"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";

type Review = { id: string; name: string; product?: string; baseUrl?: string; createdAt: string };
type Result = { items: Review[]; total: number; pageSize: number };

export function ApprovalsPage() {
  const [kind, setKind] = useState<"campaign" | "source">("campaign");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [items, setItems] = useState<Review[]>([]);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      setLoading(true); setError(""); setItems([]);
      try {
        const params = new URLSearchParams({ page: String(page), pageSize: "20", search: query.trim() });
        const response = await apiFetch(`/api/v1/lists/${kind}-reviews?${params}`, { signal: controller.signal });
        if (!response.ok) {
          setError(response.status === 401 ? "برای مشاهده موارد ابتدا وارد حساب شوید." : "دریافت موارد بررسی ممکن نشد.");
          return;
        }
        const result: Result = await response.json();
        if (controller.signal.aborted) return;
        const lastPage = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (page > lastPage) { setPage(lastPage); return; }
        setItems(result.items); setTotal(result.total);
      } catch {
        if (!controller.signal.aborted) setError("اتصال به سرور برقرار نشد.");
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    }, 250);
    return () => { window.clearTimeout(timer); controller.abort(); };
  }, [kind, page, query]);

  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / مرکز نظارت / بررسی‌ها</div>
    <div className="page-heading"><div><h1>موارد نیازمند بررسی</h1><p>کمپین‌های ارسال‌شده برای بررسی و منابع منتظر بررسی دسترسی.</p></div></div>
    <div className="notice"><p>این فهرست تنها کمپین‌ها و منابع را پوشش می‌دهد. ارسال کمپین و تأیید نهایی آن در این صفحه فعال نیست.</p></div>
    {error && <div className="notice" role="alert">{error}</div>}
    <section className="panel table-panel">
      <div className="panel-header">
        <label className="form-field">نوع مورد<select value={kind} onChange={(event) => { setPage(1); setItems([]); setLoading(true); setKind(event.target.value as "campaign" | "source"); }}><option value="campaign">کمپین‌های در بررسی</option><option value="source">منابع منتظر بررسی</option></select></label>
        <label className="search-box"><span className="sr-only">جستجو</span><input maxLength={150} value={query} onChange={(event) => { setPage(1); setItems([]); setLoading(true); setQuery(event.target.value); }} placeholder="جستجوی نام یا مشخصات"/></label>
      </div>
      <div className="table-wrap"><table><thead><tr><th>نام</th><th>{kind === "campaign" ? "محصول" : "نشانی"}</th><th>زمان ثبت</th><th>بررسی</th></tr></thead>
        <tbody>{!loading && !error && items.map((item) => <tr key={item.id}><td>{item.name}</td><td>{(kind === "campaign" ? item.product : item.baseUrl) || "—"}</td><td>{new Date(item.createdAt).toLocaleString("fa-IR")}</td><td><Link href={kind === "campaign" ? "/sales/campaigns" : "/contacts/sources"}>رفتن به فهرست</Link></td></tr>)}</tbody>
      </table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !items.length ? <div className="empty-state">موردی پیدا نشد.</div> : null}</div>
      {!loading && !error && <Pagination page={page} pageSize={20} total={total} onPageChange={(next) => { setItems([]); setLoading(true); setPage(next); }}/>}
    </section>
  </main>;
}
