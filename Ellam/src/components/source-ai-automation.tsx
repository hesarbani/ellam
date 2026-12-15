"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { apiFetch } from "@/lib/api";

type Policy = { automationAvailable: boolean; enabled: boolean; provider: string; model: string; externalTransferAuthorized: boolean; revision: number };

export function SourceAiAutomation({ sourceId }: { sourceId: string }) {
  const [policy, setPolicy] = useState<Policy | null>(null);
  const [allowExternalTransfer, setAllowExternalTransfer] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const base = `/api/v1/sources/${encodeURIComponent(sourceId)}/ai-automation`;

  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      try {
        const response = await apiFetch(base, { signal: controller.signal });
        if (!response.ok) throw new Error(response.status === 403 ? "فقط مالک یا مدیر می‌تواند تنظیمات تحلیل خودکار را ببیند." : "دریافت وضعیت تحلیل خودکار ممکن نشد.");
        const result: Policy = await response.json();
        if (!controller.signal.aborted) setPolicy(result);
      } catch (reason) { if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    }
    void load();
    return () => controller.abort();
  }, [base]);

  async function save(enabled: boolean) {
    if (!policy || busy) return;
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(base, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled, allowExternalTransfer: enabled && allowExternalTransfer, revision: policy.revision }) });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        if (response.status === 409) {
          const current = await apiFetch(base);
          if (current.ok) setPolicy(await current.json());
        }
        throw new Error(body?.error || body?.detail || (response.status === 403 ? "نقش شما مجوز تغییر این تنظیم را ندارد." : "ذخیره تنظیم انجام نشد."));
      }
      const result: Policy = await response.json();
      setPolicy(result); setAllowExternalTransfer(false);
      setMessage(result.enabled ? "تحلیل خودکار این منبع فعال شد." : "تحلیل خودکار این منبع غیرفعال شد.");
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }

  return <section aria-labelledby="source-ai-automation-title">
    <h3 id="source-ai-automation-title">تحلیل خودکار با هوش مصنوعی</h3>
    <p>این تنظیم فقط پیشنهاد اطلاعات برای کسب‌وکارهای پیدا‌شده را فعال می‌کند؛ در هر اجرای خزش حداکثر ۲۰ صفحه بررسی می‌شود و هر صفحه حداکثر ۲ تلاش دارد. این قابلیت مستقل از تحلیل ساختار سایت است.</p>
    <p>برای هر منبع جداگانه فعال می‌شود. محتوای صفحات به مدل انتخاب‌شده ارسال می‌شود و ممکن است هزینه داشته باشد. تنظیم مدل و ارائه‌دهنده در <Link href="/settings/integrations">اتصال هوش مصنوعی</Link> انجام می‌شود.</p>
    {policy && <>
      <p>وضعیت: {policy.enabled ? "فعال" : "غیرفعال"}{policy.provider && <> — ارائه‌دهنده: <span dir="ltr">{policy.provider}</span>، مدل: <span dir="ltr">{policy.model}</span></>}</p>
      {!policy.automationAvailable && <p>تحلیل خودکار در سرور در دسترس نیست؛ فعال‌سازی تا آماده شدن این قابلیت ممکن نخواهد بود.</p>}
      {policy.enabled && policy.externalTransferAuthorized && <p>انتقال محتوای صفحات به ارائه‌دهنده خارجی برای این منبع مجاز شده است.</p>}
      {!policy.enabled && <label><input type="checkbox" checked={allowExternalTransfer} onChange={(event) => setAllowExternalTransfer(event.target.checked)} disabled={busy || !policy.automationAvailable} /> انتقال محتوای صفحات این منبع به ارائه‌دهنده خارجی و هزینه احتمالی آن را می‌پذیرم. برای مدل محلی نیازی به این اجازه نیست.</label>}
      <div className="dialog-actions"><button type="button" className="button button-secondary" disabled={busy || (!policy.enabled && !policy.automationAvailable)} onClick={() => void save(!policy.enabled)}>{busy ? "در حال ذخیره..." : policy.enabled ? "غیرفعال کردن تحلیل خودکار" : "فعال کردن تحلیل خودکار"}</button></div>
    </>}
    {error && <p className="form-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
  </section>;
}
