"use client";

import { useEffect, useState } from "react";
import { apiFetch } from "@/lib/api";
import { SourceBrowserSession } from "@/components/source-browser-session";

type AccessMode = "Public" | "BearerToken" | "BrowserSession";
type AccessSettings = { mode: AccessMode; hasToken: boolean; operational: boolean };

export function SourceAccessSettings({ sourceId, sourceUrl }: { sourceId: string; sourceUrl: string }) {
  const [settings, setSettings] = useState<AccessSettings | null>(null);
  const [mode, setMode] = useState<AccessMode>("Public");
  const [token, setToken] = useState("");
  const [clearToken, setClearToken] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const path = `/api/v1/sources/${encodeURIComponent(sourceId)}/access`;

  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      try {
        const response = await apiFetch(path, { signal: controller.signal });
        if (!response.ok) throw new Error(response.status === 403 ? "فقط مدیر یا مالک می‌تواند تنظیمات دسترسی را ببیند." : "دریافت تنظیمات دسترسی ممکن نشد.");
        const data: AccessSettings = await response.json();
        if (!controller.signal.aborted) { setSettings(data); setMode(data.mode); }
      } catch (reason) {
        if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد.");
      }
    }
    void load();
    return () => controller.abort();
  }, [path]);

  async function save() {
    if (token && (token.length < 16 || !/^[A-Za-z0-9._~+/-]+=*$/.test(token))) {
      setError("قالب توکن معتبر نیست؛ توکن باید حداقل ۱۶ کاراکتر و با قالب استاندارد Bearer باشد.");
      return;
    }
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(path, {
        method: "PUT", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ mode, ...(token ? { token } : {}), clearToken }),
      });
      if (!response.ok) {
        const data = await response.json().catch(() => null);
        throw new Error(data?.detail || data?.error || (response.status === 403 ? "نقش شما مجوز تغییر تنظیمات را ندارد." : "ذخیره تنظیمات ممکن نشد."));
      }
      const data: AccessSettings = await response.json();
      setSettings(data); setMode(data.mode); setToken(""); setClearToken(false); setMessage("تنظیمات دسترسی ثبت شد.");
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد.");
    } finally { setBusy(false); }
  }

  return <section>
    <div className="website-profile-section-heading"><h3>روش دسترسی به منبع</h3><p>روش مناسب این سایت را انتخاب کنید. تنظیم هر سایت مستقل از سایر منابع است.</p></div>
    {error && <p className="form-error" role="alert">{error}</p>}
    {message && <p role="status">{message}</p>}
    {!settings ? (!error && <p>در حال دریافت تنظیمات...</p>) : <form onSubmit={(event) => { event.preventDefault(); void save(); }}>
      <div className="dialog-fields"><label className="form-field">روش دسترسی
        <select value={mode} onChange={(event) => { setMode(event.target.value as AccessMode); setMessage(""); }} disabled={busy}>
          <option value="Public">عمومی، بدون ورود</option>
          <option value="BearerToken">API با توکن</option>
          <option value="BrowserSession">نشست مرورگر</option>
        </select>
      </label></div>
      {mode === "BearerToken" && <>
        <p>توکن حساب مجاز را دستی وارد کنید. مقدار ذخیره‌شده نمایش داده نمی‌شود؛ برای حفظ آن این فیلد را خالی بگذارید.</p>
        <div className="dialog-fields"><label className="form-field">توکن API<input type="password" dir="ltr" autoComplete="off" maxLength={4096} value={token} onChange={(event) => { setToken(event.target.value); if (event.target.value) setClearToken(false); }} disabled={busy || clearToken} /></label></div>
        <p>{settings.hasToken ? "توکن برای این منبع ذخیره شده است." : "هنوز توکنی برای این منبع ثبت نشده است."}</p>
      </>}
      {settings.hasToken && <label><input type="checkbox" checked={clearToken} onChange={(event) => { setClearToken(event.target.checked); if (event.target.checked) setToken(""); }} disabled={busy} /> حذف توکن ذخیره‌شده هنگام ثبت تنظیمات</label>}
      {mode === "BrowserSession" && <p className="notice">پس از ذخیره روش دسترسی می‌توانید مرورگر اختصاصی را باز کنید. خزش صفحات نیازمند ورود هنوز باید جداگانه تأیید شود.</p>}
      {mode === "BearerToken" && <p className="notice">خزش با توکن فقط برای دریافت صفحات HTML همان میزبان پشتیبانی می‌شود. دریافت پاسخ JSON از API و ورود با کد تأیید خودکار هنوز پشتیبانی نمی‌شوند؛ عملکرد هر سایت باید جداگانه آزموده شود.</p>}
      {mode === "BearerToken" && <p>تا زمان تکمیل و تأیید روش دسترسی، مسیرهای پیش‌نمایش، بازخوانی کسب‌وکار، نقشه سایت و تحلیل هوشمند برای صفحات نیازمند ورود قابل استفاده نیستند. هیچ کد تأیید یا توکنی به‌طور خودکار از سایت دریافت نمی‌شود.</p>}
      {mode === "Public" && <p>صفحات عمومی بدون ارسال توکن منبع بررسی می‌شوند.</p>}
      <div className="dialog-actions"><button type="submit" className="button button-primary" disabled={busy}>{busy ? "در حال ذخیره..." : "ذخیره تنظیمات"}</button></div>
    </form>}
    {settings?.mode === "BrowserSession" && mode === "BrowserSession" && <SourceBrowserSession sourceId={sourceId} sourceUrl={sourceUrl} />}
  </section>;
}
