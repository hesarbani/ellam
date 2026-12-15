"use client";

import { useEffect, useState } from "react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type IndexedPage = { id: string; url: string; title: string | null; pageType: string | null; httpStatus: number | null; lastObservedAt: string | null };
type Result = { items: IndexedPage[]; totalCount: number; page: number; pageSize: number };

export function SourceIndexedPages({ sourceId }: { sourceId: string }) {
  const [page, setPage] = useState(1);
  const [input, setInput] = useState("");
  const [search, setSearch] = useState("");
  const [data, setData] = useState<Result | null>(null);
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    const controller = new AbortController();
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (search) params.set("search", search);
    async function load() {
      try {
        const response = await apiFetch(`/api/v1/sources/${sourceId}/pages?${params}`, { signal: controller.signal });
        if (!response.ok) throw new Error(response.status === 403 ? "اجازه مشاهده صفحات این منبع را ندارید." : response.status === 401 ? "نشست شما منقضی شده است." : "دریافت صفحات منبع ممکن نشد.");
        const result: Result = await response.json();
        if (controller.signal.aborted) return;
        setData(result); setError("");
      } catch (reason) {
        if (!controller.signal.aborted) { setData(null); setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
      } finally { if (!controller.signal.aborted) setLoading(false); }
    }
    void load();
    return () => controller.abort();
  }, [sourceId, page, search]);

  return <section aria-label="صفحات شناسایی‌شده منبع">
    <h3>صفحات شناسایی‌شده منبع</h3>
    <form className="row-actions" onSubmit={(event) => { event.preventDefault(); const next = input.trim(); if (page !== 1 || next !== search) { setLoading(true); setPage(1); setSearch(next); } }}>
      <label className="form-field">جست‌وجو در عنوان یا نشانی<input value={input} onChange={(event) => setInput(event.target.value)} /></label>
      <button className="button" type="submit">جست‌وجو</button>
    </form>
    {error && <p className="form-error" role="alert">{error}</p>}
    <div className="table-wrap"><table><thead><tr><th>عنوان</th><th>نشانی</th><th>نوع صفحه</th><th>وضعیت HTTP</th><th>آخرین مشاهده</th></tr></thead><tbody>
      {data?.items.map((item) => <tr key={item.id}><td>{item.title || "—"}</td><td><a href={item.url} target="_blank" rel="noopener noreferrer" dir="ltr">{item.url}</a></td><td>{item.pageType || "—"}</td><td>{item.httpStatus ?? "—"}</td><td>{item.lastObservedAt ? new Date(item.lastObservedAt).toLocaleString("fa-IR") : "—"}</td></tr>)}
    </tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !data?.items.length ? <div className="empty-state">صفحه‌ای یافت نشد.</div> : null}</div>
    {data && <Pagination page={data.page} pageSize={data.pageSize} total={data.totalCount} onPageChange={(next) => { setLoading(true); setPage(next); }}/>} 
  </section>;
}
