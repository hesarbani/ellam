"use client";

import { useCallback, useEffect, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";

type BrowserStatus = { status: "closed" | "opening" | "open" | "failed"; message?: string | null; startedAt?: string | null };
type BrowserPreview = { authStatus: string; message: string; saveDisposition?: string | null; partyDisposition?: "Person" | "Business" | "NeedsReview" | null; advertiser?: { kind: "person" | "business" | "unknown"; reason: string; evidence: string[] }; professionalProfile?: { profileUrl: string; businessName: string | null } | null; location?: { locationText: string | null; address: string | null; latitude: number | null; longitude: number | null } | null; observation: { sourceUrl: string; title: string; phones: string[] }; contactResult: { status: "completed" | "failed"; phones: string[]; errorCode: string | null } | null };

const saveMessages: Record<string, string> = {
  Saved: "آگهی شماره‌دار ثبت یا به‌روزرسانی شد؛ آگهی تکراری جدید ایجاد نشد.",
  ChatOnly: "این آگهی فقط چت دارد و ثبت نشد.",
  Unavailable: "شماره تماس قابل تأیید نبود؛ آگهی ثبت نشد.",
  Invalid: "اطلاعات لازم برای ثبت معتبر نبود؛ آگهی ثبت نشد.",
  SourceChanged: "منبع هنگام بررسی تغییر کرد؛ آگهی ثبت نشد.",
};

const contactErrors: Record<string, string> = {
  CONTACT_CONTROL_NOT_FOUND: "دکمه نمایش اطلاعات تماس در صفحه پیدا نشد.",
  CONTACT_CONTROL_AMBIGUOUS: "دکمه نمایش اطلاعات تماس به‌طور مشخص قابل تشخیص نبود.",
  CONTACT_ACCESS_DENIED: "سایت دسترسی به اطلاعات تماس را نپذیرفت؛ وضعیت ورود و دسترسی حساب را بررسی کنید.",
  CONTACT_RATE_LIMITED: "سایت تعداد درخواست‌ها را محدود کرده است؛ بعداً دوباره تلاش کنید.",
  CONTACT_HTTP_ERROR: "درخواست اطلاعات تماس با خطای سایت مواجه شد.",
  CONTACT_RESPONSE_TOO_LARGE: "پاسخ اطلاعات تماس بیش از اندازه مجاز بود.",
  CONTACT_RESPONSE_INVALID: "ساختار پاسخ اطلاعات تماس قابل پردازش نبود.",
  CONTACT_NOT_AVAILABLE: "اطلاعات تماس برای این آگهی دریافت نشد.",
};

const labels: Record<BrowserStatus["status"], string> = {
  closed: "مرورگر بسته است",
  opening: "در حال باز کردن مرورگر",
  open: "مرورگر باز است",
  failed: "باز کردن مرورگر ناموفق بود",
};

export function SourceBrowserSession({ sourceId, sourceUrl }: { sourceId: string; sourceUrl: string }) {
  const [session, setSession] = useState<BrowserStatus | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [previewUrl, setPreviewUrl] = useState("");
  const [preview, setPreview] = useState<BrowserPreview | null>(null);
  const [previewError, setPreviewError] = useState("");
  const [previewBusy, setPreviewBusy] = useState(false);
  const [revealContact, setRevealContact] = useState(false);
  const [saveAdvertisement, setSaveAdvertisement] = useState(false);
  const path = `/api/v1/sources/${encodeURIComponent(sourceId)}/browser-session`;
  let isDivar = false;
  try { isDivar = new URL(sourceUrl).hostname.toLowerCase() === "divar.ir"; } catch { /* Invalid source URLs cannot use the preview. */ }

  const refresh = useCallback(async (signal?: AbortSignal) => {
    try {
      const response = await apiFetch(path, { signal });
      if (!response.ok) throw new Error(response.status === 403 ? "فقط مدیر یا مالک می‌تواند نشست مرورگر را مدیریت کند." : "دریافت وضعیت مرورگر ممکن نشد.");
      const data: BrowserStatus = await response.json();
      if (!signal?.aborted) { setSession(data); setError(""); }
    } catch (reason) {
      if (!signal?.aborted) setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد.");
    }
  }, [path]);

  useEffect(() => {
    const controller = new AbortController();
    const initial = window.setTimeout(() => void refresh(controller.signal), 0);
    const timer = window.setInterval(() => void refresh(controller.signal), 10000);
    return () => { controller.abort(); window.clearTimeout(initial); window.clearInterval(timer); };
  }, [refresh]);

  async function change(action: "start" | "stop") {
    setBusy(true); setError("");
    try {
      const response = await apiFetch(`${path}/${action}`, { method: "POST" });
      if (!response.ok) {
        const data = await response.json().catch(() => null);
        throw new Error(data?.detail || data?.error || (response.status === 403 ? "نقش شما مجوز این عملیات را ندارد." : "عملیات مرورگر انجام نشد."));
      }
      await refresh();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد.");
    } finally { setBusy(false); }
  }

  async function previewPage() {
    setPreviewBusy(true); setPreviewError(""); setPreview(null);
    try {
      const response = await apiFetch(`${path}/preview`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ url: previewUrl.trim(), revealContact, saveAdvertisement: revealContact && saveAdvertisement }),
      });
      if (!response.ok) {
        const data = await response.json().catch(() => null);
        throw new Error(data?.detail || data?.error || (response.status === 403 ? "نقش شما مجوز این عملیات را ندارد." : "پیش‌نمایش آگهی ممکن نشد."));
      }
      setPreview(await response.json() as BrowserPreview);
    } catch (reason) {
      setPreviewError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد.");
    } finally { setPreviewBusy(false); }
  }

  const running = session?.status === "open" || session?.status === "opening";
  return <section aria-label="مرورگر اختصاصی منبع">
    <h4>ورود به سایت با مرورگر</h4>
    <p>مرورگر روی همان کامپیوتری باز می‌شود که سرویس اعلام روی آن اجرا شده است. در صورت اجرای سرویس ویندوز بدون محیط دسکتاپ قابل مشاهده، ورود تعاملی در دسترس نیست.</p>
    <p>شماره تلفن و کد پیامک را فقط در خود سایت وارد کنید و کد، کوکی یا توکن را برای دیگران نفرستید.</p>
    <p className="notice">باز بودن مرورگر به معنی ورود موفق یا فعال بودن خزش اطلاعات تماس نیست. پس از ورود، عملکرد هر سایت باید جداگانه بررسی شود.</p>
    {session && <p role="status">وضعیت: {labels[session.status] ?? "نامشخص"}{session.message ? ` — ${session.message}` : ""}</p>}
    {error && <p className="form-error" role="alert">{error}</p>}
    <div className="dialog-actions">
      <button type="button" className="button button-primary" onClick={() => void change("start")} disabled={busy || previewBusy || !session || running}>باز کردن مرورگر و ورود</button>
      <button type="button" className="button button-secondary" onClick={() => void change("stop")} disabled={busy || previewBusy || !running}>بستن مرورگر</button>
      <button type="button" className="button button-secondary" onClick={() => void refresh()} disabled={busy}>به‌روزرسانی وضعیت</button>
    </div>
    {isDivar && <><h4>آزمایش یک آگهی دیوار</h4>
    <p>پس از ورود و بستن مرورگر، نشانی یک آگهی مجاز دیوار را بدون پارامتر یا بخش اضافی وارد کنید. نتیجه فقط با انتخاب گزینه ثبت ذخیره می‌شود.</p>
    <form onSubmit={(event) => { event.preventDefault(); void previewPage(); }}>
      <div className="dialog-fields"><label className="form-field">نشانی آگهی<input type="url" dir="ltr" value={previewUrl} onChange={(event) => setPreviewUrl(event.target.value)} placeholder="https://divar.ir/v/..." required disabled={previewBusy} /></label></div>
      <label><input type="checkbox" checked={revealContact} onChange={(event) => { setRevealContact(event.target.checked); if (!event.target.checked) setSaveAdvertisement(false); }} disabled={previewBusy} /> درخواست نمایش شماره برای همین آگهی در صورت وجود دکمه مربوطه</label>
      <p>با انتخاب این گزینه مرورگر روی دکمه نمایش اطلاعات تماس این آگهی کلیک می‌کند و سایت ممکن است درخواست جداگانه‌ای دریافت کند. بدون انتخاب آن، تنها شماره‌های قابل مشاهده بررسی می‌شوند.</p>
      <label><input type="checkbox" checked={saveAdvertisement} onChange={event => setSaveAdvertisement(event.target.checked)} disabled={previewBusy || !revealContact} /> ثبت آگهی در صورت دریافت شماره معتبر</label>
      <p>آگهی فقط‌چت، دارای خطا یا فاقد شماره معتبر ثبت نمی‌شود. آگهی تکراری به‌روزرسانی می‌شود.</p>
      <div className="dialog-actions"><button type="submit" className="button button-secondary" disabled={busy || previewBusy || running || !session}>{previewBusy ? "در حال دریافت پیش‌نمایش..." : "آزمایش آگهی"}</button></div>
    </form>
    {previewError && <p className="form-error" role="alert">{previewError}</p>}
    {preview && <div role="status">
      <p>{preview.message}</p>
      <p>عنوان مشاهده‌شده: {preview.observation.title || "یافت نشد"}</p>
      {preview.professionalProfile ? <p>پروفایل کسب‌وکار: {preview.professionalProfile.businessName || "نام مشخص نیست"}</p> : preview.advertiser && <p>نوع آگهی‌دهنده: {preview.advertiser.kind === "person" ? "شخصی" : preview.advertiser.kind === "business" ? "کسب‌وکار" : "نامشخص"} {preview.advertiser.reason === "conflicting_evidence" ? "(نشانه‌های صفحه با هم تعارض دارند)" : preview.advertiser.kind === "unknown" ? "(اطلاعات صریح کافی در صفحه یافت نشد)" : "(بر اساس اطلاعات صریح صفحه؛ تأیید مستقل نشده است)"}</p>}
      {preview.location?.locationText && <p>موقعیت اعلام‌شده: {preview.location.locationText}</p>}
      {preview.location?.address && <p>نشانی: {preview.location.address}</p>}
      {preview.location?.latitude != null && preview.location.longitude != null && <p dir="ltr">{preview.location.latitude}, {preview.location.longitude}</p>}
      <p>شماره‌های مشاهده‌شده: {preview.observation.phones.length ? preview.observation.phones.join("، ") : "شماره‌ای در محتوای مشاهده‌شده پیدا نشد."}</p>
      {preview.contactResult?.status === "completed" && <p>شماره‌های دریافت‌شده پس از درخواست نمایش: {preview.contactResult.phones.length ? preview.contactResult.phones.join("، ") : "شماره‌ای برگردانده نشد."}</p>}
      {preview.contactResult?.status === "failed" && <p className="form-error">{contactErrors[preview.contactResult.errorCode ?? ""] ?? "دریافت اطلاعات تماس انجام نشد."}</p>}
      {preview.saveDisposition && <p>{saveMessages[preview.saveDisposition] ?? "وضعیت ثبت مشخص نشد؛ فهرست آگهی‌ها را بررسی کنید."} {preview.saveDisposition === "Saved" && <Link href="/contacts/advertisements">مشاهده آگهی‌های منابع</Link>}</p>}
      {preview.partyDisposition && <p>{preview.partyDisposition === "Person" ? "مخاطب شخصی ثبت یا به آگهی مرتبط شد." : preview.partyDisposition === "Business" ? "کسب‌وکار به آگهی مرتبط شد." : "برای تعیین شخص یا کسب‌وکار، این آگهی به بررسی نیاز دارد."}</p>}
      <p>این نتیجه تأیید ورود یا تضمین دسترسی به شماره تماس نیست.</p>
    </div>}</>}
  </section>;
}
