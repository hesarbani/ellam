"use client";
import { useEffect, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";
import { crawlerErrorDescription } from "@/lib/crawler-errors";
import { Pagination } from "@/components/pagination";
import { JobReviewsDialog } from "@/components/job-reviews-dialog";

type Job = { id: string; kind: string; status: string; attempts: number; createdAt: string; availableAt: string; leaseExpiresAt: string | null; completedAt: string | null; lastErrorCode: string | null };
const statusLabels: Record<string, string> = { Pending: "در انتظار", Leased: "در حال پردازش", Completed: "تکمیل‌شده", DeadLetter: "ناموفق", NeedsReview: "نیازمند بررسی" };
const formatDate = (value: string | null) => value ? new Intl.DateTimeFormat("fa-IR", { dateStyle: "short", timeStyle: "short" }).format(new Date(value)) : "—";
export function JobsPage({ errorsOnly = false }: { errorsOnly?: boolean }) {
  const [items, setItems] = useState<Job[]>([]); const [page, setPage] = useState(1); const [total, setTotal] = useState(0); const [query, setQuery] = useState(""); const [message, setMessage] = useState("در حال دریافت عملیات...");
  const [reviewing, setReviewing] = useState<Job | null>(null);
  useEffect(() => { const controller = new AbortController(); const timer = window.setTimeout(() => {
    setMessage("\u062f\u0631 \u062d\u0627\u0644 \u062f\u0631\u06cc\u0627\u0641\u062a \u0639\u0645\u0644\u06cc\u0627\u062a...");
    const params = new URLSearchParams({ page: String(page), pageSize: "20", search: query.trim(), errorsOnly: String(errorsOnly) });
    apiFetch("/api/v1/jobs?" + params, { signal: controller.signal }).then(async (response) => {
      if (controller.signal.aborted) return;
      if (response.status === 401) { setMessage("برای مشاهده عملیات وارد حساب شوید."); return; }
      if (response.status === 403) { setMessage("نقش شما مجوز مشاهده عملیات را ندارد."); return; }
      if (!response.ok) throw new Error();
      const result: { items: Job[]; total: number; pageSize: number } = await response.json();
      if (controller.signal.aborted) return;
      const last = Math.max(1, Math.ceil(result.total / result.pageSize));
      if (page > last) { setPage(last); return; }
      setItems(result.items); setTotal(result.total); setMessage("");
    }).catch(() => { if (!controller.signal.aborted) setMessage("دریافت عملیات ممکن نشد."); });
  }, 250); return () => { window.clearTimeout(timer); controller.abort(); }; }, [page, query, errorsOnly]);
  return <main className="page-content"><div className="breadcrumbs"><Link href="/">پیشخوان</Link> / مرکز نظارت / عملیات</div><div className="page-heading"><div><h1>{errorsOnly ? "خطاهای صف" : "عملیات صف"}</h1><p>{errorsOnly ? "کارهای دارای خطای ثبت‌شده و موارد ناموفق یا نیازمند بررسی در صف. این صفحه همه خطاهای سامانه را پوشش نمی‌دهد." : "وضعیت کارهای ثبت‌شده در صف پایدار؛ نتیجه نیازمند بررسی به معنی ارسال موفق یا ناموفق قطعی نیست."}</p></div></div>{message && <div className="notice" role="status">{message}</div>}<section className="panel table-panel"><div className="panel-header"><h2>{errorsOnly ? "خطاهای صف" : "کارهای پس‌زمینه"}</h2><label className="search-box"><span className="sr-only">جستجوی نوع یا کد خطا</span><input value={query} onChange={(event) => { setPage(1); setMessage("در حال دریافت عملیات..."); setQuery(event.target.value); }} placeholder="جستجوی نوع یا کد خطا" maxLength={100}/></label></div><div className="table-wrap"><table><thead><tr><th>نوع</th><th>وضعیت</th><th>تلاش</th><th>ثبت</th><th>زمان اجرا</th><th>کد خطا</th><th>بررسی</th></tr></thead><tbody>{!message && items.map((job) => <tr key={job.id}><td>{job.kind}</td><td>{statusLabels[job.status] ?? job.status}</td><td>{job.attempts.toLocaleString("fa-IR")}</td><td>{formatDate(job.createdAt)}</td><td>{formatDate(job.availableAt)}</td><td>{crawlerErrorDescription(job.lastErrorCode) && <div>{crawlerErrorDescription(job.lastErrorCode)}</div>}<span dir="ltr">{job.lastErrorCode ?? "—"}</span></td><td><button type="button" className="button button-secondary" onClick={() => setReviewing(job)}>سابقه بررسی</button></td></tr>)}</tbody></table>{!message && !items.length && <div className="empty-state">کاری در صف پیدا نشد.</div>}</div>{!message && <Pagination page={page} pageSize={20} total={total} onPageChange={(next) => { setMessage("در حال دریافت عملیات..."); setPage(next); }}/>}</section>{reviewing && <JobReviewsDialog job={reviewing} onClose={() => setReviewing(null)}/>}</main>;
}
