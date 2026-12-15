"use client";

import { useCallback, useEffect, useState } from "react";
import { apiFetch } from "@/lib/api";
import { CrawlScheduleItems } from "@/components/crawl-schedule-items";

type Schedule = {
  enabled: boolean;
  listingUrl: string;
  targetUrls?: string[] | null;
  supportsMultipleTargets?: boolean;
  continuousAvailable?: boolean;
  continuousEnabled?: boolean;
  intervalSeconds: number;
  processingPerMinute: number;
  revision: number;
  nextRunAt: string | null;
  lastRunAt: string | null;
  lastErrorCode: string | null;
  pendingCount: number;
  processedCount: number;
  skippedCount: number;
  failedCount: number;
};

function date(value: string | null | undefined) {
  return value ? new Date(value).toLocaleString("fa-IR") : "—";
}

function scheduleError(code: string) {
  if (code === "LISTING_AUTH_REQUIRED" || code === "BROWSER_AUTH_REQUIRED") return "نشست دیوار نیاز به ورود مجدد دارد؛ از بخش روش دسترسی وارد حساب شوید.";
  if (code === "LISTING_RATE_LIMITED" || code === "BROWSER_RATE_LIMITED") return "دیوار تعداد درخواست‌ها را محدود کرده است؛ پیش از فعال‌سازی مجدد وضعیت محدودیت را بررسی کنید.";
  if (code === "LISTING_ACCESS_CHALLENGE" || code === "BROWSER_ACCESS_CHALLENGE") return "دیوار تأیید حساب یا کپچا خواسته است. پردازش متوقف شده و آگهی‌ها در صف مانده‌اند. از بخش روش دسترسی مرورگر را باز کنید، تأیید را خودتان انجام دهید، مرورگر را ببندید و سپس برنامه را دوباره فعال و ذخیره کنید.";
  if (code === "LISTING_ACCESS_DENIED" || code === "BROWSER_ACCESS_DENIED") return "دسترسی به دیوار محدود شده است؛ وضعیت حساب را در بخش روش دسترسی بررسی کنید.";
  if (code === "PROFILE_IN_USE") return "مرورگر اختصاصی منبع در حال استفاده است؛ آن را ببندید و وضعیت را بررسی کنید.";
  if (code === "LISTING_SHARED_BUDGET_EXHAUSTED" || code === "BROWSER_SHARED_BUDGET_EXHAUSTED") return "سهمیه داخلی درخواست‌های مرورگر پر شده است؛ پس از پایان محدودیت وضعیت را بررسی کنید.";
  return `آخرین خطای ثبت‌شده: ${code}. وضعیت برنامه و دسترسی منبع را بررسی کنید.`;
}

function validateTargets(targets: string[]): string | null {
  const normalized = new Set<string>();
  for (const target of targets) {
    try {
      const url = new URL(target);
      if (url.protocol !== "https:" || url.hostname !== "divar.ir" || url.port || url.username || url.password || url.search || url.hash || !/^\/s\/[^/]+(?:\/[^/]+)*$/.test(url.pathname)) {
        return "هر محدوده باید نشانی فهرست شهر یا دسته دیوار، مانند https://divar.ir/s/iran، بدون پارامتر یا بخش اضافی باشد.";
      }
      if (normalized.has(url.href)) return "نشانی محدوده‌ها نباید تکراری باشد.";
      normalized.add(url.href);
    } catch { return "نشانی هر محدوده را به‌صورت کامل وارد کنید."; }
  }
  return null;
}

export function SourceCrawlSchedule({ sourceId }: { sourceId: string }) {
  const [schedule, setSchedule] = useState<Schedule | null>(null);
  const [continuousEnabled, setContinuousEnabled] = useState(false);
  const [targetUrls, setTargetUrls] = useState<string[]>([""]);
  const [intervalSeconds, setIntervalSeconds] = useState(60);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const base = `/api/v1/sources/${sourceId}/crawl-schedule`;

  const load = useCallback(async (signal?: AbortSignal, preserveDraft = false) => {
    try {
      const response = await apiFetch(base, { signal });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        throw new Error(response.status === 401 ? "نشست شما منقضی شده است." : response.status === 403 ? "فقط مالک یا مدیر مجاز به تنظیم خزش دوره‌ای است." : body?.error ?? body?.detail ?? "دریافت تنظیمات خزش دوره‌ای ممکن نشد.");
      }
      const data: Schedule = await response.json();
      if (signal?.aborted) return false;
      setSchedule(data);
      if (!preserveDraft) { setContinuousEnabled(data.continuousEnabled ?? false); setTargetUrls(data.targetUrls?.length ? data.targetUrls : [data.listingUrl]); setIntervalSeconds(data.intervalSeconds); }
      setError("");
      return true;
    } catch (reason) {
      if (!signal?.aborted) setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد.");
      return false;
    } finally { if (!signal?.aborted) setLoading(false); }
  }, [base]);

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(() => void load(controller.signal), 0);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [load]);

  async function save() {
    if (!schedule || saving) return;
    setSaving(true); setError(""); setMessage("");
    try {
      const targets = targetUrls.map((url) => url.trim());
      const targetError = validateTargets(targets);
      if (targetError) throw new Error(targetError);
      const response = await apiFetch(base, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: schedule.enabled, listingUrl: targets[0], targetUrls: targets, intervalSeconds, processingPerMinute: 1, revision: schedule.revision, ...(schedule.continuousAvailable || continuousEnabled !== (schedule.continuousEnabled ?? false) ? { continuousEnabled } : {}) }) });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        throw new Error(response.status === 401 ? "نشست شما منقضی شده است." : response.status === 403 ? "نقش شما مجوز تغییر تنظیمات را ندارد." : body?.error ?? body?.detail ?? (response.status === 409 ? "تنظیمات تغییر کرده است؛ پیش از ذخیره مجدد، وضعیت را به‌روزرسانی کنید." : "ذخیره تنظیمات ممکن نشد."));
      }
      if (await load()) setMessage("تنظیمات ثبت شد. وضعیت پردازش را جداگانه بررسی کنید.");
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setSaving(false); }
  }

  async function toggleSchedule() {
    if (!schedule || saving) return;
    setSaving(true); setError(""); setMessage("");
    try {
      const targets = schedule.supportsMultipleTargets ? schedule.targetUrls : [schedule.listingUrl];
      if (!targets?.length || validateTargets(targets)) throw new Error("محدوده ذخیره‌شده معتبر نیست؛ ابتدا تنظیمات را اصلاح و ذخیره کنید.");
      const response = await apiFetch(base, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: !schedule.enabled, listingUrl: targets[0], targetUrls: targets, intervalSeconds: schedule.intervalSeconds, processingPerMinute: schedule.processingPerMinute, revision: schedule.revision, continuousEnabled: schedule.continuousEnabled }) });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        throw new Error(response.status === 401 ? "نشست شما منقضی شده است." : response.status === 403 ? "نقش شما مجوز تغییر وضعیت خزش را ندارد." : body?.error ?? body?.detail ?? (response.status === 409 ? "وضعیت تغییر کرده است؛ ابتدا آن را به‌روزرسانی کنید." : "تغییر وضعیت خزش ممکن نشد."));
      }
      if (await load(undefined, true)) setMessage(schedule.enabled ? "خزش متوقف شد؛ آگهی‌های صف حفظ می‌شوند." : "برنامه خزش دوباره فعال شد؛ وضعیت پردازش را بررسی کنید.");
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setSaving(false); }
  }

  return <section>
    <div className="website-profile-section-heading"><h3>خزش دوره‌ای دیوار</h3><p>فهرست شهر یا دسته را در بازه تعیین‌شده بررسی و آگهی‌های تازه را برای پردازش نگهداری کنید.</p></div>
    <p className="notice">در هر نوبت فقط بخشی از فهرست مشاهده می‌شود؛ آگهی‌هایی که بین دو نوبت ظاهر و از فهرست خارج شوند ممکن است کشف نشوند. کشف همه آگهی‌ها تضمین نمی‌شود. سقف پیش‌فرض درخواست تماس ۱۴۴۰ تلاش در روز و فاصله آن‌ها حداقل یک دقیقه است. روشن بودن برنامه به معنی موفقیت یا فعال بودن اجرای جاری نیست.</p>
    {loading ? <p role="status">در حال دریافت تنظیمات...</p> : schedule && <>
      <div className="dialog-actions">
        <button type="button" className={schedule.enabled ? "button" : "button button-primary"} disabled={saving} onClick={() => void toggleSchedule()}>{saving ? "در حال تغییر وضعیت..." : schedule.enabled ? "توقف موقت خزش" : "ادامه خزش"}</button>
      </div>
      <p>این دکمه کشف و پردازش آگهی‌ها را متوقف یا ادامه می‌دهد و از تنظیمات ذخیره‌شده استفاده می‌کند. آگهی‌های صف حفظ می‌شوند؛ ممکن است اتمام کار جاری کمی زمان ببرد.</p>
      <form onSubmit={(event) => { event.preventDefault(); void save(); }}>
        <div className="dialog-fields">
          {targetUrls.map((url, index) => <label className="form-field" key={index}>نشانی فهرست شهر یا دسته {index + 1}<input type="url" dir="ltr" required maxLength={1000} value={url} onChange={(event) => setTargetUrls((current) => current.map((item, position) => position === index ? event.target.value : item))} placeholder="https://divar.ir/s/iran"/>{targetUrls.length > 1 && <button type="button" className="button" onClick={() => setTargetUrls((current) => current.filter((_, position) => position !== index))}>حذف این محدوده</button>}</label>)}
          <label className="form-field">فاصله بررسی فهرست (ثانیه)<input type="number" required min={60} max={86400} step={1} value={intervalSeconds} onChange={(event) => setIntervalSeconds(Number(event.target.value))}/></label>
        </div>
        {schedule.supportsMultipleTargets && <><p>محدوده‌ها به نوبت بررسی می‌شوند؛ فاصله هر محدوده به تعداد محدوده‌ها بستگی دارد. حداکثر ۱۰ محدوده می‌توانید اضافه کنید.</p>
        <button type="button" className="button" disabled={targetUrls.length >= 10} onClick={() => setTargetUrls((current) => [...current, ""])}>افزودن شهر یا دسته</button></>}
        <p><label><input type="checkbox" checked={continuousEnabled} disabled={!schedule.continuousAvailable && !schedule.continuousEnabled} onChange={(event) => setContinuousEnabled(event.target.checked)}/> استفاده از نشست پیوسته مرورگر</label></p>
        {!schedule.continuousAvailable && <p>خزش پیوسته در پیکربندی فعلی سرور در دسترس نیست. {schedule.continuousEnabled ? "تنظیم قبلی حفظ شده است؛ می‌توانید آن را غیرفعال کنید." : "برای استفاده از آن، تنظیم سرور باید فعال شود."}</p>}
        <div className="dialog-actions"><button type="submit" className="button button-primary" disabled={saving}>{saving ? "در حال ذخیره..." : "ذخیره تنظیمات"}</button><button type="button" className="button" disabled={saving} onClick={() => { setMessage(""); void load(); }}>به‌روزرسانی وضعیت</button></div>
      </form>
      <h4>وضعیت ثبت‌شده</h4>
      <p>برنامه: {schedule.enabled ? "فعال" : "غیرفعال"} · روش ثبت‌شده: {schedule.continuousEnabled ? (schedule.continuousAvailable ? "نشست پیوسته" : "نشست پیوسته (در سرور در دسترس نیست)") : "دوره‌ای"} · آخرین بررسی: {date(schedule.lastRunAt)} · بررسی بعدی: {date(schedule.nextRunAt)}</p>
      {schedule.lastErrorCode && <p className="form-error" role="alert">{scheduleError(schedule.lastErrorCode)}</p>}
      <p>در انتظار: {(schedule.pendingCount ?? 0).toLocaleString("fa-IR")} · پردازش‌شده: {(schedule.processedCount ?? 0).toLocaleString("fa-IR")} · کنارگذاشته‌شده: {(schedule.skippedCount ?? 0).toLocaleString("fa-IR")} · ناموفق: {(schedule.failedCount ?? 0).toLocaleString("fa-IR")}</p>
      <CrawlScheduleItems sourceId={sourceId}/>
    </>}
    {error && <p className="form-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
  </section>;
}
