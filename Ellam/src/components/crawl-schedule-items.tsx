"use client";

import { useEffect, useState } from "react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type Item = { id: string; externalId: string; url: string; status: string; lastErrorCode: string | null; createdAt: string; updatedAt: string };
type Items = { items: Item[]; total: number };
const labels: Record<string, string> = { Pending: "در انتظار", Processing: "در حال پردازش", Completed: "پردازش‌شده", Skipped: "کنارگذاشته‌شده", NeedsReview: "نیازمند بررسی" };

function itemError(code: string | null) {
  if (!code) return "—";
  if (code === "CONTINUOUS_AD_NOT_VISIBLE") return "آگهی فعلاً در محدوده انتخاب‌شده دیده نمی‌شود؛ در صف باقی مانده است.";
  if (code === "CONTINUOUS_SCOPE_CHANGED") return "محدوده خزش تغییر کرده است؛ آگهی نیاز به بررسی دارد.";
  if (code === "BROWSER_ACCESS_CHALLENGE" || code === "LISTING_ACCESS_CHALLENGE") return "دیوار تأیید دستی حساب را درخواست کرده است.";
  if (code === "BROWSER_AUTH_REQUIRED" || code === "LISTING_AUTH_REQUIRED") return "ورود دوباره به دیوار لازم است.";
  if (code === "BROWSER_RATE_LIMITED" || code === "LISTING_RATE_LIMITED") return "دیوار درخواست‌ها را محدود کرده است.";
  return code;
}

export function CrawlScheduleItems({ sourceId }: { sourceId: string }) {
  const [page, setPage] = useState(1);
  const [status, setStatus] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [data, setData] = useState<Items | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      setLoading(true); setError("");
      try {
        const query = new URLSearchParams({ page: String(page), pageSize: "20" });
        if (status) query.set("status", status);
        const response = await apiFetch(`/api/v1/sources/${sourceId}/crawl-schedule/items?${query}`, { signal: controller.signal });
        if (!response.ok) throw new Error(response.status === 401 ? "نشست شما منقضی شده است." : response.status === 403 ? "اجازه مشاهده این فهرست را ندارید." : "دریافت آگهی‌های کشف‌شده ممکن نشد.");
        const result: Items = await response.json();
        if (!controller.signal.aborted) setData(result);
      } catch (reason) {
        if (!controller.signal.aborted) { setData(null); setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
      } finally { if (!controller.signal.aborted) setLoading(false); }
    }, 0);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [sourceId, page, status, refresh]);

  return <section>
    <h4>آگهی‌های کشف‌شده</h4>
    <p>کشف آگهی به معنی استخراج شماره یا ثبت اطلاعات آن نیست.</p>
    <label>وضعیت پردازش <select value={status} onChange={(event) => { setPage(1); setStatus(event.target.value); }}><option value="">همه وضعیت‌ها</option>{Object.entries(labels).map(([key, label]) => <option key={key} value={key}>{label}</option>)}</select></label>{" "}
    <button type="button" className="button" disabled={loading} onClick={() => setRefresh((value) => value + 1)}>به‌روزرسانی فهرست</button>
    <div className="table-wrap"><table><thead><tr><th>شناسه آگهی</th><th>وضعیت</th><th>زمان کشف</th><th>آخرین تغییر</th><th>خطا</th></tr></thead><tbody>
      {!loading && data?.items.map((item) => <tr key={item.id}><td><a href={item.url} target="_blank" rel="noreferrer">{item.externalId}</a></td><td>{labels[item.status] ?? item.status}</td><td>{new Date(item.createdAt).toLocaleString("fa-IR")}</td><td>{new Date(item.updatedAt).toLocaleString("fa-IR")}</td><td>{itemError(item.lastErrorCode)}</td></tr>)}
    </tbody></table>{loading ? <div className="empty-state" role="status">در حال دریافت...</div> : !error && !data?.items.length ? <div className="empty-state">آگهی‌ای یافت نشد.</div> : null}</div>
    {error && <p className="form-error" role="alert">{error}</p>}
    {!loading && !error && data && <Pagination page={page} pageSize={20} total={data.total} onPageChange={setPage}/>}
  </section>;
}
