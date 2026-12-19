"use client";
import { audienceLabel } from "@/config/navigation";

import { AdvertisementReviewDialog } from "./advertisement-reviews-page";
import Link from "next/link";
import { useEffect, useState } from "react";
import { Search } from "lucide-react";
import { Pagination } from "@/components/pagination";
import { SearchableFilterSelect } from "@/components/searchable-filter-select";
import { apiFetch } from "@/lib/api";

type Advertisement = { id: string; url: string; title: string; categoryPathJson: string; observedAt: string; phones: string[]; partyKind?: string | null; sourceName: string; reviewId?: string | null; reviewReason?: string | null };
type Result = { canReview: boolean; items: Advertisement[]; total: number; page: number; pageSize: number };
const PAGE_SIZE = 20;

function categoryText(json: string): string {
  try {
    const data: unknown = JSON.parse(json);
    if (!Array.isArray(data)) return "—";
    const names = data.flatMap((entry: unknown) => {
      if (typeof entry === "string") return [entry];
      if (entry && typeof entry === "object" && "name" in entry && typeof entry.name === "string") return [entry.name];
      if (entry && typeof entry === "object" && "Name" in entry && typeof entry.Name === "string") return [entry.Name];
      return [];
    });
    return names.join(" / ") || "—";
  } catch { return "—"; }
}

function safeSourceUrl(value: string): string | undefined {
  try { const url = new URL(value); return url.protocol === "https:" && !url.username && !url.password ? url.href : undefined; }
  catch { return undefined; }
}

function partyText(item: Advertisement): string {
  if (item.reviewReason) return "نیازمند بررسی";
  if (item.partyKind === "Person") return "شخصی؛ ثبت در مخاطبین";
  if (item.partyKind === "Business") return "کسب‌وکار؛ ثبت در کسب‌وکارها";
  return "هنوز تعیین نشده";
}

export function SourceAdvertisementsPage({ initialPending }: { initialPending: boolean }) {
  const [pending, setPending] = useState(initialPending);
  const [canReview, setCanReview] = useState(false);
  const [selected, setSelected] = useState<Advertisement | null>(null);
  const [revision, setRevision] = useState(0);
  function filterPending(value: boolean) {
    setPending(value);
    setPage(1);
    setLoading(true);
    window.history.replaceState(null, "", value ? "?review=pending" : window.location.pathname);
  }
  const [items, setItems] = useState<Advertisement[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [search, setSearch] = useState("");
  const [sourceId, setSourceId] = useState("");
  const [sourceName, setSourceName] = useState("");
  const [categoryId, setCategoryId] = useState("");
  const [categoryName, setCategoryName] = useState("");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      setLoading(true); setError("");
      try {
        const params = new URLSearchParams({ page: String(page), pageSize: String(PAGE_SIZE), search: search.trim() });
        if (pending) params.set("pendingOnly", "true");
        if (sourceId) params.set("sourceId", sourceId);
        if (categoryId) params.set("categoryId", categoryId);
        const response = await apiFetch(`/api/v1/source-advertisements?${params}`, { signal: controller.signal });
        if (response.status === 401) throw new Error("برای مشاهده آگهی‌ها وارد حساب شوید.");
        if (response.status === 403) throw new Error("برای بررسی آگهی‌ها نقش مدیر یا مالک لازم است.");
        if (!response.ok) throw new Error("دریافت آگهی‌ها ممکن نشد؛ اتصال و وضعیت پایگاه داده را بررسی کنید.");
        const data: Result = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(data.total / PAGE_SIZE));
        if (page > last) { setPage(last); return; }
        setCanReview(data.canReview); setItems(data.items); setTotal(data.total);
      } catch (reason) {
        if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : "دریافت آگهی‌ها ممکن نشد.");
      } finally { if (!controller.signal.aborted) setLoading(false); }
    }, 250);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [page, search, sourceId, categoryId, pending, revision]);

  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / {audienceLabel} / آگهی‌های منابع</div>
    <div className="page-heading"><div><div className="eyebrow"><span/> {audienceLabel}</div><h1>آگهی‌های منابع</h1><p>آگهی‌های ذخیره‌شده را جست‌وجو کنید و هویت آگهی‌دهنده را بررسی کنید.</p></div></div>
    <div className="notice"><div><strong>اطلاعات ثبت‌شده</strong><p>نمایش شماره به معنی اجازه تماس یا ارسال پیام نیست. فهرست فقط آگهی‌های ثبت‌شده را نشان می‌دهد و خالی بودن آن به معنی نبود آگهی در سایت نیست.</p></div></div>
    <section className="panel table-panel">
      <div className="panel-header"><div><h2>{pending ? "آگهی‌های در انتظار بررسی" : "فهرست آگهی‌ها"}</h2><p>{total.toLocaleString("fa-IR")} مورد</p></div><label className="search-box"><Search size={17}/><span className="sr-only">جستجوی عنوان</span><input maxLength={150} value={search} onChange={event => { setPage(1); setSearch(event.target.value); }} placeholder="جستجو در عنوان آگهی"/></label></div>
      <div className={`grid grid-cols-1 gap-4 border-b border-slate-200 p-4 ${canReview || pending ? "md:grid-cols-3" : "md:grid-cols-2"}`}>
        {(canReview || pending) && <label className="form-field">وضعیت بررسی<select value={pending ? "pending" : "all"} onChange={event => filterPending(event.target.value === "pending")}>
          <option value="all">همهٔ آگهی‌ها</option><option value="pending">در انتظار بررسی</option>
        </select></label>}
        <div className="form-field"><span>منبع</span><SearchableFilterSelect kind="source" value={sourceId} label={sourceName} onChange={(id, name) => { setPage(1); setSourceId(id); setSourceName(name); setCategoryId(""); setCategoryName(""); }}/></div>
        <div className="form-field"><span>دسته منبع</span><SearchableFilterSelect key={sourceId} kind="source-category" sourceId={sourceId} value={categoryId} label={categoryName} onChange={(id, name) => { setPage(1); setCategoryId(id); setCategoryName(name); }}/></div>
      </div>
      {error && <p className="form-error" role="alert">{error}</p>}
      <div className="table-wrap"><table><thead><tr><th>عنوان</th><th>دسته‌بندی منبع</th><th>وضعیت آگهی‌دهنده</th><th>شماره‌های مشاهده‌شده</th><th>زمان مشاهده</th><th>منبع آگهی</th></tr></thead><tbody>
        {!loading && !error && items.map(item => <tr key={item.id}><td>{item.title}<div className="text-xs text-slate-500">{item.sourceName}</div></td><td>{categoryText(item.categoryPathJson)}</td><td>{item.reviewId && item.reviewReason ? <button type="button" className="button button-secondary" onClick={() => setSelected(item)}>بررسی آگهی</button> : partyText(item)}</td><td dir="ltr">{item.phones.length ? item.phones.join("، ") : "—"}</td><td>{new Date(item.observedAt).toLocaleString("fa-IR")}</td><td>{safeSourceUrl(item.url) ? <a href={safeSourceUrl(item.url)} target="_blank" rel="noopener noreferrer">مشاهده آگهی</a> : "—"}</td></tr>)}
      </tbody></table>{loading ? <div className="empty-state" role="status">در حال دریافت...</div> : !error && items.length === 0 ? <div className="empty-state">آگهی ثبت‌شده‌ای برای این جستجو پیدا نشد.</div> : null}</div>
      {!loading && !error && <Pagination page={page} pageSize={PAGE_SIZE} total={total} onPageChange={setPage}/>}
    </section>
    {selected?.reviewId && selected.reviewReason && <AdvertisementReviewDialog
      selected={{ id: selected.reviewId, title: selected.title, phones: selected.phones, reason: selected.reviewReason, url: safeSourceUrl(selected.url) ?? "" }}
      onClose={() => setSelected(null)}
      onResolved={() => { setSelected(null); setLoading(true); setRevision(value => value + 1); }}
    />}
  </main>;
}
