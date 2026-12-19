"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import Link from "next/link";
import { Pagination } from "@/components/pagination";
import { SourceIndexedPages } from "@/components/source-indexed-pages";
import { apiFetch } from "@/lib/api";

import { crawlerErrorDescription } from "@/lib/crawler-errors";

type CrawlRun = { hostAvailableAt?: string; nextAttemptAt?: string; lastRetryReason?: string; lastFetchedAt?: string; ambiguousCategoryPages?: number; id: string; status: string; stopReason?: string | null; canResume?: boolean; resumeBlockReason?: string | null; maxPages: number; maxDepth: number; fullCrawl?: boolean; discoveredPages?: number; pendingPages?: number; createdAt: string; processedPages: number; foundBusinesses: number; failedPages: number };
type CrawlPage = { items: CrawlRun[]; total: number; pageSize: number };
const reasons: Record<string, string> = { SOURCE_CHANGED: "منبع تغییر کرده یا تعلیق شده است", HTTP_403: "سایت دسترسی به صفحه را ممنوع کرده است", HTTP_429: "سایت تعداد درخواست را محدود کرده است", SITEMAP_HTTP_403: "دسترسی به نقشه سایت ممنوع است", SITEMAP_HTTP_429: "سایت تعداد درخواست را محدود کرده است", SITEMAP_DOCUMENT_LIMIT: "به سقف تنظیم‌شده تعداد نقشه‌های سایت رسیده است", SITEMAP_CHANGED_OR_INVALID: "نقشه سایت هنگام پردازش تغییر کرده یا نامعتبر است", SITEMAP_FETCH_UNAVAILABLE: "دریافت نقشه سایت ممکن نشد", SITEMAP_INVALID_OR_UNAVAILABLE: "نقشه سایت نامعتبر یا در دسترس نیست" };
const statuses: Record<string, string> = { Pending: "در انتظار", Running: "در حال اجرا", Paused: "موقتاً متوقف", Cancelled: "لغو شده", Completed: "پایان یافته", Stopped: "متوقف شده" };

function stopReasonDescription(reason: string): string {
  const known = crawlerErrorDescription(reason);
  if (known) return known;
  if (reason === "HANDLER_EXCEPTION") return "پردازش خزش به علت خطای داخلی متوقف شده است؛ علت دقیق از این وضعیت مشخص نیست.";
  if (reason === "LEASE_EXPIRED") return "مهلت پردازش خزش پایان یافته است؛ پس از بررسی وضعیت، می‌توانید ادامه خزش را امتحان کنید.";
  if (reason === "PROFILE_IN_USE") return "مرورگر اختصاصی این منبع باز است؛ آن را ببندید و سپس ادامه دهید.";
  if (reason === "SESSION_PROFILE_NOT_FOUND") return "نشست مرورگری پیدا نشد؛ در پروفایل سایت وارد دیوار شوید.";
  if (reason === "LISTING_COVERAGE_INCOMPLETE") return "مشاهده محدود انجام شد؛ پوشش کامل فهرست تأیید نشده است.";
  if (reason === "DIVAR_CONTACT_BUDGET_EXHAUSTED") return "سقف یا فاصله درخواست اطلاعات تماس فعال است. پس از سپری شدن زمان محدودیت، ادامه خزش را بزنید؛ سهمیه بازنشانی نمی‌شود.";
  if (reason === "BROWSER_SHARED_BUDGET_EXHAUSTED" || reason === "LISTING_SHARED_BUDGET_EXHAUSTED") return "سقف داخلی درخواست‌های مشترک مرورگر پر شده است؛ این پیام به معنی مسدود شدن توسط دیوار نیست. پس از سپری شدن بازه محدودیت، دکمه ادامه را بزنید. اگر سقف روزانه پر شده باشد باید تا بازنشانی آن صبر کنید.";
  if (reason === "LISTING_AUTH_REQUIRED" || reason === "DIVAR_AUTH_REQUIRED" || reason === "BROWSER_AUTH_REQUIRED") return "نشست دیوار نیاز به ورود مجدد دارد؛ در پروفایل سایت مرورگر را باز و وارد شوید.";
  if (["LISTING_ACCESS_CHALLENGE", "LISTING_ACCESS_DENIED", "LISTING_RATE_LIMITED", "DIVAR_ACCESS_CHALLENGE", "DIVAR_ACCESS_DENIED", "DIVAR_RATE_LIMITED", "BROWSER_ACCESS_CHALLENGE", "BROWSER_ACCESS_DENIED", "BROWSER_RATE_LIMITED", "CONTACT_ACCESS_DENIED", "CONTACT_RATE_LIMITED"].includes(reason)) return "دیوار دسترسی یا تعداد درخواست‌ها را محدود کرده است؛ پیش از تلاش مجدد وضعیت حساب را بررسی کنید.";
  if (["SITEMAP_HTTP_301", "SITEMAP_HTTP_302", "SITEMAP_HTTP_303", "SITEMAP_HTTP_307", "SITEMAP_HTTP_308"].includes(reason))
    return "نشانی نقشه سایت به نشانی دیگری تغییر مسیر می‌دهد؛ نشانی مستقیم نقشه سایت را بررسی کنید.";
  if (reason === "SITEMAP_HTTP_404") return "نقشه سایت در نشانی واردشده پیدا نشد؛ نشانی را بررسی کنید.";
  if (reason === "SITEMAP_INVALID") return "نقشه سایت معتبر نیست یا قابل پردازش نیست؛ محتوای آن را بررسی کنید.";
  if (reason === "PROFILE_REVOKED") return "پروفایل مورد استفاده غیرفعال یا تغییر کرده است؛ پیش از بازپردازش دوباره آن را بررسی کنید.";
  if (reason === "SOURCE_ACCESS_NOT_READY") return "روش دسترسی انتخاب‌شده هنوز برای خزش فعال نیست؛ تنظیمات دسترسی منبع را بررسی کنید.";
  if (reason === "SOURCE_AUTH_EXPIRED") return "سایت توکن را نپذیرفت یا اعتبار آن پایان یافته است. توکن جدید را در پروفایل سایت، بخش روش دسترسی ثبت کنید و خزش را دوباره شروع کنید.";
  if (reason === "SOURCE_ACCESS_FETCH_FAILED") return "دریافت صفحه ناموفق بود، ولی علت دقیق در اجرای قبلی ثبت نشده است؛ از این پیام نمی‌توان نتیجه گرفت توکن نامعتبر است.";
  if (reason === "SOURCE_FETCH_NON_HTML") return "پاسخ سایت HTML نیست؛ استخراج این نوع پاسخ هنوز پشتیبانی نمی‌شود.";
  if (reason === "SOURCE_FETCH_TOO_LARGE") return "حجم پاسخ صفحه از حد مجاز بیشتر است.";
  if (reason === "SOURCE_FETCH_ENCODING") return "رمزگذاری صفحه معتبر یا پشتیبانی‌شده نیست.";
  if (reason === "SOURCE_FETCH_UNSAFE_ADDRESS") return "نشانی صفحه مقصد عمومی مجاز نیست.";
  if (/^HTTP_[1-5]\d\d$/.test(reason)) return `سایت وضعیت ${reason.slice(5)} را برای صفحه برگرداند؛ نشانی و وضعیت صفحه را بررسی کنید.`;
  if (reason === "SOURCE_ACCESS_CHANGED") return "تنظیمات دسترسی هنگام خزش تغییر کرد؛ تنظیمات را بررسی و خزش جدید شروع کنید.";
  if (reason === "USER_PAUSED") return "خزش به درخواست کاربر موقتاً متوقف شده است.";
  if (reason === "USER_CANCELLED") return "خزش به درخواست کاربر لغو شده است.";
  return Object.hasOwn(reasons, reason) ? reasons[reason] : "علت توقف مشخص نیست. وضعیت عامل و صف را بررسی کنید.";
}

export function SourceCrawlDialog({ source, onClose }: { source: { id: string; name: string; baseUrl: string }; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [page, setPage] = useState(1);
  const [items, setItems] = useState<CrawlRun[]>([]);
  const [total, setTotal] = useState(0);
  const [maxPages, setMaxPages] = useState(50);
  const [maxDepth, setMaxDepth] = useState(2);
  const isDivar = (() => { try { return new URL(source.baseUrl).hostname === "divar.ir"; } catch { return false; } })();
  const [fullCrawl, setFullCrawl] = useState(!isDivar);
  const [startUrl, setStartUrl] = useState(source.baseUrl);
  const [sitemapUrl, setSitemapUrl] = useState("");
  const [loading, setLoading] = useState(true);
  const [starting, setStarting] = useState(false);
  const [error, setError] = useState("");
  const [startError, setStartError] = useState("");
  const [message, setMessage] = useState("");
  const [showPages, setShowPages] = useState(false);
  const [actionBusy, setActionBusy] = useState<string | null>(null);
  const [actionError, setActionError] = useState("");
  const [actionMessage, setActionMessage] = useState("");

  useEffect(() => { const node = dialog.current; node?.showModal(); return () => node?.close(); }, []);
  const load = useCallback(async (signal?: AbortSignal) => {
    try {
      const params = new URLSearchParams({ page: String(page), pageSize: "10" });
      const response = await apiFetch(`/api/v1/sources/${source.id}/crawl-runs?${params}`, { signal });
      if (signal?.aborted) return;
      if (!response.ok) { setError(response.status === 403 ? "فقط مالک یا مدیر مجاز به مشاهده و شروع خزش است." : response.status === 401 ? "نشست شما منقضی شده است." : "دریافت وضعیت خزش ممکن نشد."); return; }
      const data: CrawlPage = await response.json();
      if (signal?.aborted) return;
      const last = Math.max(1, Math.ceil(data.total / data.pageSize));
      if (page > last) { setPage(last); return; }
      setItems(data.items); setTotal(data.total); setError("");
    } catch { if (!signal?.aborted) setError("اتصال به سرور برقرار نشد."); }
    finally { if (!signal?.aborted) setLoading(false); }
  }, [page, source.id]);

  useEffect(() => {
    const controller = new AbortController();
    const initial = window.setTimeout(() => void load(controller.signal), 0);
    const timer = window.setInterval(() => void load(controller.signal), 5000);
    return () => { controller.abort(); window.clearTimeout(initial); window.clearInterval(timer); };
  }, [load]);

  async function start() {
    if (starting) return;
    setStarting(true); setStartError(""); setMessage("");
    try {
      const response = await apiFetch(`/api/v1/sources/${source.id}/crawl`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(isDivar ? { fullCrawl: false, maxPages, maxDepth, startUrl: startUrl.trim() } : fullCrawl ? { fullCrawl: true, maxPages: 0, maxDepth: 0, sitemapUrl: sitemapUrl.trim() || null, startUrl: startUrl.trim() } : { fullCrawl: false, maxPages, maxDepth, startUrl: startUrl.trim() }) });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        setStartError(response.status === 403 ? "نقش شما مجوز شروع خزش را ندارد." : response.status === 401 ? "نشست شما منقضی شده است." : (response.status < 500 && typeof body?.error === "string" ? body.error : null) ?? (response.status === 409 ? "یک خزش فعال برای این منبع وجود دارد یا منبع تغییر کرده است." : "شروع خزش ممکن نشد؛ وضعیت منبع و محدوده را بررسی کنید."));
        return;
      }
      setMessage("درخواست خزش ثبت شد. وضعیت به‌صورت خودکار تازه می‌شود.");
      if (page !== 1) setPage(1); else await load();
    } catch { setStartError("اتصال به سرور برقرار نشد."); }
    finally { setStarting(false); }
  }

  async function control(runId: string, operation: "pause" | "resume" | "cancel") {
    if (actionBusy || (operation === "cancel" && !window.confirm("خزش لغو شود؟ این اجرا دیگر قابل ادامه نخواهد بود."))) return;
    setActionBusy(runId); setActionError(""); setActionMessage("");
    try {
      const response = await apiFetch(`/api/v1/sources/${source.id}/crawl-runs/${runId}/${operation}`, { method: "POST" });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        setActionError(response.status === 401 ? "نشست شما منقضی شده است." : response.status === 403 ? "نقش شما مجوز کنترل خزش را ندارد." : response.status === 404 ? "اجرای خزش پیدا نشد." : (response.status < 500 && typeof body?.error === "string" ? body.error : null) ?? (response.status === 409 ? "وضعیت اجرا تغییر کرده یا منبع برای این عملیات مناسب نیست." : "عملیات انجام نشد."));
        return;
      }
      setActionMessage(operation === "pause" ? "خزش موقتاً متوقف شد. درخواست جاری ممکن است تا پایان مهلت خود ادامه یابد، اما نتیجه آن ثبت نمی‌شود." : operation === "resume" ? "خزش برای ادامه در صف قرار گرفت." : "خزش لغو شد. درخواست جاری ممکن است تا پایان مهلت خود ادامه یابد، اما نتیجه آن ثبت نمی‌شود.");
      await load();
    } catch { setActionError("اتصال به سرور برقرار نشد؛ نتیجه عملیات را در وضعیت اجرا بررسی کنید."); }
    finally { setActionBusy(null); }
  }

  return <dialog ref={dialog} className="record-dialog" aria-labelledby="crawl-title" onCancel={(event) => { event.preventDefault(); if (!starting) onClose(); }}>
    <div className="dialog-header"><div><h2 id="crawl-title">خزش {source.name}</h2><p>بررسی صفحات همین منبع در محدوده تعیین‌شده</p></div><button type="button" className="icon-button" onClick={onClose} disabled={starting} aria-label="بستن"><X size={20}/></button></div>
    <div className="notice"><p>خزش در محدوده منبع بررسی‌شده انجام می‌شود. تعداد کل صفحات سایت از پیش معلوم نیست؛ پیشرفت فقط نسبت به پیوندهای کشف‌شده تاکنون نمایش داده می‌شود و ممکن است با کشف پیوندهای جدید کاهش یابد. تشخیص محتوای همه صفحات پشتیبانی نمی‌شود.</p><Link href="/contacts/organizations" onClick={onClose}>مشاهده کسب‌وکارهای ثبت‌شده</Link></div>
    <form onSubmit={(event) => { event.preventDefault(); void start(); }}>
      {isDivar ? <>
        <div className="dialog-fields"><label className="form-field">نشانی فهرست شهر یا دسته دیوار<input type="url" maxLength={1000} dir="ltr" required value={startUrl} onChange={(event) => setStartUrl(event.target.value)} placeholder="https://divar.ir/s/tehran"/></label><label className="form-field">حداکثر تعداد صفحه<input type="number" min={2} max={200} required value={maxPages} onChange={(event) => setMaxPages(Number(event.target.value))}/></label><label className="form-field">حداکثر عمق پیوند<input type="number" min={1} max={5} required value={maxDepth} onChange={(event) => setMaxDepth(Number(event.target.value))}/></label></div>
        <p className="notice">خزش مرورگری محدود است و پوشش همه آگهی‌های فهرست را تضمین نمی‌کند. پیش از شروع روش دسترسی مرورگری را تنظیم و وارد حساب دیوار شوید. آگهی‌های بدون شماره ثبت نمی‌شوند. <Link href="/contacts/advertisements" onClick={onClose}>مشاهده آگهی‌های ثبت‌شده</Link></p>
      </> : <div className="dialog-fields"><label className="form-field">نشانی شروع در محدوده منبع<input type="url" maxLength={1000} dir="ltr" required value={startUrl} onChange={(event) => setStartUrl(event.target.value)} placeholder={source.baseUrl}/></label><label className="form-field">نوع خزش<select value={fullCrawl ? "full" : "limited"} onChange={(event) => setFullCrawl(event.target.value === "full")}><option value="full">خزش کامل</option><option value="limited">خزش محدود</option></select></label>{fullCrawl ? <label className="form-field">نشانی نقشه سایت (اختیاری)<input type="url" maxLength={1000} dir="ltr" value={sitemapUrl} onChange={(event) => setSitemapUrl(event.target.value)} placeholder="https://example.com/sitemap.xml"/></label> : <><label className="form-field">حداکثر تعداد صفحه<input type="number" min={1} max={200} required value={maxPages} onChange={(event) => setMaxPages(Number(event.target.value))}/></label><label className="form-field">حداکثر عمق پیوند<input type="number" min={0} max={5} required value={maxDepth} onChange={(event) => setMaxDepth(Number(event.target.value))}/></label></>}</div>}
      <div className="dialog-actions"><button type="submit" className="button button-primary" disabled={starting || loading || !!error}>{starting ? "در حال ثبت..." : "شروع خزش"}</button></div>
    </form>
    {error && <p className="form-error" role="alert">{error}</p>}{startError && <p className="form-error" role="alert">{startError}</p>}{message && <p role="status">{message}</p>}{actionError && <p className="form-error" role="alert">{actionError}</p>}{actionMessage && <p role="status">{actionMessage}</p>}
    <div className="table-wrap"><table><thead><tr><th>زمان شروع درخواست</th><th>وضعیت</th><th>محدوده</th><th>پیشرفت پیوندهای کشف‌شده</th><th>در انتظار</th><th>کسب‌وکارهای جدید</th><th>صفحات ناموفق</th><th>عملیات</th></tr></thead><tbody>{items.map((item) => <tr key={item.id}><td>{new Date(item.createdAt).toLocaleString("fa-IR")}</td><td>{statuses[item.status] ?? "نامشخص"}{item.stopReason && <div>{stopReasonDescription(item.stopReason)}</div>}
      {item.lastRetryReason && <div>آخرین خطای صف • {stopReasonDescription(item.lastRetryReason)}</div>}
      {item.lastFetchedAt && <div>آخرین دریافت • {new Date(item.lastFetchedAt).toLocaleString("fa-IR")}</div>}
      {item.nextAttemptAt && <div>نوبت صف • {new Date(item.nextAttemptAt).toLocaleString("fa-IR")}</div>}
      {item.hostAvailableAt && <div>محدودیت درخواست دامنه تا {new Date(item.hostAvailableAt).toLocaleString("fa-IR")}</div>}</td><td>{item.fullCrawl ? "کامل" : `${item.maxPages.toLocaleString("fa-IR")} / ${item.maxDepth.toLocaleString("fa-IR")}`}</td><td>{item.discoveredPages === undefined ? item.processedPages.toLocaleString("fa-IR") : <><progress value={Math.min(item.processedPages, item.discoveredPages)} max={Math.max(item.discoveredPages, 1)} aria-label="پیشرفت نسبت به پیوندهای کشف‌شده"/><div>{item.processedPages.toLocaleString("fa-IR")} از {item.discoveredPages.toLocaleString("fa-IR")} کشف‌شده</div></>}</td><td>{item.pendingPages?.toLocaleString("fa-IR") ?? "—"}</td><td>{item.foundBusinesses.toLocaleString("fa-IR")}</td><td>{item.failedPages.toLocaleString("fa-IR")}
      {item.processedPages > 0 && <div>نرخ خطا { (item.failedPages / item.processedPages).toLocaleString("fa-IR", { style: "percent", maximumFractionDigits: 1 }) }</div>}
      {!!item.ambiguousCategoryPages && <div>{item.ambiguousCategoryPages.toLocaleString("fa-IR")} صفحه با دستهٔ مبهم</div>}</td><td><div className="row-actions">{actionBusy === item.id ? <span role="status">در حال ثبت...</span> : <>{["Pending", "Running"].includes(item.status) && <button type="button" className="button" disabled={!!actionBusy} onClick={() => void control(item.id, "pause")}>توقف موقت</button>}{item.canResume && <button type="button" className="button button-primary" disabled={!!actionBusy} onClick={() => void control(item.id, "resume")}>ادامه خزش</button>}{item.resumeBlockReason && <span>{item.resumeBlockReason}</span>}{["Pending", "Running", "Paused"].includes(item.status) && <button type="button" className="button" disabled={!!actionBusy} onClick={() => void control(item.id, "cancel")}>لغو خزش</button>}</>}</div></td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !items.length ? <div className="empty-state">اجرایی ثبت نشده است.</div> : null}</div>
    {!loading && <Pagination page={page} pageSize={10} total={total} onPageChange={(next) => { setLoading(true); setPage(next); }}/>}<div className="dialog-actions"><button type="button" className="button" onClick={() => setShowPages((shown) => !shown)} aria-expanded={showPages}>{showPages ? "پنهان کردن صفحات منبع" : "مشاهده صفحات منبع"}</button><button type="button" className="button button-secondary" onClick={onClose} disabled={starting}>بستن</button></div>
    {showPages && <SourceIndexedPages sourceId={source.id}/>}
  </dialog>;
}
