"use client";

import { useEffect, useState, type FormEvent } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";

type Settings = { embeddingModel?: string | null; provider: string | null; model: string | null; hasApiKey: boolean; localIp: string | null; localPort: number | null };
type IntegrationSummary = { ai: { configured: boolean; provider: string | null; model: string | null; hasApiKey: boolean }; communications: { channelCount: number; statuses: Record<string, number>; externalDeliveryEnabled: boolean }; browser: { configuredSources: number; sessions: { sourceId: string; state: { status: string; message: string; startedAt: string | null } }[] }; integrationsCanSendRealMessages: boolean };

export function AiSettingsPage() {
  const [settings, setSettings] = useState<Settings | null>(null);
  const [provider, setProvider] = useState("Ollama");
  const [localIp, setLocalIp] = useState("127.0.0.1");
  const [localPort, setLocalPort] = useState("11434");
  const [model, setModel] = useState("");
  const [embedding, setEmbedding] = useState("");
  const [key, setKey] = useState("");
  const [loading, setLoading] = useState(true);
  const [accessible, setAccessible] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const [integrationSummary, setIntegrationSummary] = useState<IntegrationSummary | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      try {
        const response = await apiFetch("/api/v1/settings/ai", { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (response.status === 404) return;
        if (!response.ok) { setAccessible(false); setError(response.status === 403 ? "فقط مالک می‌تواند تنظیمات هوش مصنوعی را مشاهده کند." : response.status === 401 ? "برای مشاهده تنظیمات وارد حساب شوید." : "دریافت تنظیمات ممکن نشد."); return; }
        const data: Settings = await response.json();
        if (!controller.signal.aborted) { setSettings(data); setProvider(data.provider ?? "Ollama"); setModel(data.model ?? ""); setEmbedding(data.embeddingModel ?? ""); setLocalIp(data.localIp ?? "127.0.0.1"); setLocalPort(String(data.localPort ?? 11434)); }
      } catch { if (!controller.signal.aborted) { setAccessible(false); setError("اتصال به سرور برقرار نشد."); } }
      finally { if (!controller.signal.aborted) setLoading(false); }
    }
    void load();
    return () => controller.abort();
  }, []);

  useEffect(() => { const controller = new AbortController(); apiFetch("/api/v1/settings/integrations", { signal: controller.signal }).then(async response => { if (!response.ok) return; const value: IntegrationSummary = await response.json(); if (!controller.signal.aborted) setIntegrationSummary(value); }).catch(() => undefined); return () => controller.abort(); }, []);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch("/api/v1/settings/ai", { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ provider, model: model.trim(), embeddingModel: provider==="Ollama" ? embedding.trim() || null : null, apiKey: provider === "OpenAICompatible" ? key || null : null, localIp: localIp.trim(), localPort: Number(localPort) }) });
      if (!response.ok) { const result = await response.json().catch(()=>null); setError(response.status === 403 ? "فقط مالک می‌تواند تنظیمات را تغییر دهد." : result?.error ?? "ذخیره انجام نشد؛ مدل و کلید API را بررسی کنید."); return; }
      setKey("");
      const current = await apiFetch("/api/v1/settings/ai");
      if (!current.ok) { setError("تنظیمات ذخیره شد، اما دریافت وضعیت جدید ممکن نشد."); return; }
      const data: Settings = await current.json(); setSettings(data); setModel(data.model ?? ""); setEmbedding(data.embeddingModel ?? ""); setMessage("تنظیمات ذخیره شد.");
    } catch { setError("اتصال به سرور برقرار نشد."); } finally { setBusy(false); }
  }

  async function test() {
    if (busy) return;
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch("/api/v1/settings/ai/test", { method: "POST" });
      if (!response.ok) { setError(response.status === 403 ? "فقط مالک می‌تواند اتصال را آزمایش کند." : "آزمایش اتصال ناموفق بود؛ تنظیمات، شبکه و دسترسی ارائه‌دهنده را بررسی کنید."); return; }
      const report = await response.json();
      setMessage(report.dimensions ? "اتصال مدل متن و مدل برداری موفق بود. ابعاد بردار " + report.dimensions.toLocaleString("fa-IR") : "آزمایش اتصال موفق بود.");
    } catch { setError("اتصال به سرور برقرار نشد."); } finally { setBusy(false); }
  }

  async function remove() {
    if (busy || !window.confirm("تنظیمات و کلید ذخیره‌شده حذف شوند؟")) return;
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch("/api/v1/settings/ai", { method: "DELETE" });
      if (!response.ok) { setError("حذف تنظیمات انجام نشد."); return; }
      setSettings(null); setProvider("Ollama"); setModel(""); setEmbedding(""); setKey(""); setMessage("تنظیمات حذف شد.");
    } catch { setError("اتصال به سرور برقرار نشد."); } finally { setBusy(false); }
  }

  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / تنظیمات / اتصال هوش مصنوعی</div>
    <div className="page-heading"><div><h1>اتصال هوش مصنوعی</h1><p>تنظیم ارائه‌دهنده و مدل برای قابلیت‌های هوشمند.</p></div></div>
    <div className="notice"><p>فقط یک اتصال فعال ذخیره می‌شود؛ با تغییر ارائه‌دهنده، تنظیمات و کلید قبلی جایگزین می‌شوند. Ollama می‌تواند روی همین سرور یا شبکه خصوصی باشد. ارتباط محلی رمزگذاری نشده است؛ از شبکه مورد اعتماد و مدل واقعاً محلی استفاده کنید.</p></div>
    {error && <div className="notice" role="alert">{error}</div>}{message && <div className="notice" role="status">{message}</div>}
    {integrationSummary && <section className="panel table-panel"><div className="panel-header"><h2>وضعیت اتصال‌های سامانه</h2></div><div className="table-wrap"><table><thead><tr><th>اتصال</th><th>وضعیت</th><th>جزئیات</th></tr></thead><tbody><tr><td>هوش مصنوعی</td><td>{integrationSummary.ai.configured ? "تنظیم شده" : "تنظیم نشده"}</td><td>{integrationSummary.ai.provider ? `${integrationSummary.ai.provider} · ${integrationSummary.ai.model}` : "—"}{integrationSummary.ai.hasApiKey ? " · کلید ذخیره شده" : ""}</td></tr><tr><td>پیام و تماس بیرونی</td><td>{integrationSummary.communications.externalDeliveryEnabled ? "فعال" : "غیرفعال"}</td><td>{integrationSummary.communications.channelCount.toLocaleString("fa-IR")} کانال ثبت شده؛ ارسال بیرونی فعال نیست.</td></tr><tr><td>نشست مرورگر منابع</td><td>{integrationSummary.browser.configuredSources.toLocaleString("fa-IR")} منبع تنظیم‌شده</td><td>{integrationSummary.browser.sessions.map(x => `${x.sourceId.slice(0, 8)}: ${x.state.status}`).join("، ") || "نشستی تنظیم نشده است."}</td></tr></tbody></table></div></section>}
    {loading ? <p>در حال دریافت تنظیمات...</p> : accessible ? <section className="panel"><form onSubmit={save}>
      <div className="dialog-fields"><label className="form-field">ارائه‌دهنده<select value={provider} disabled={busy} onChange={(event) => { const selected = event.target.value; setProvider(selected); setKey(""); setEmbedding(""); setModel(""); setLocalIp("127.0.0.1"); setLocalPort(selected==="OpenAICompatible"?"8000":"11434"); }}><option value="Ollama">Ollama محلی</option><option value="OpenAICompatible">سرور محلی سازگار با OpenAI</option></select></label>
        <label className="form-field">شناسه مدل<input required maxLength={128} dir="ltr" value={model} disabled={busy} onChange={(event) => setModel(event.target.value)} placeholder={provider === "Ollama" ? "model:tag" : "نام مدل"}/></label>
        {provider === "Ollama" && <label className="form-field">مدل برداری دانش (اختیاری)<input dir="ltr" maxLength={128} value={embedding} disabled={busy} onChange={e=>setEmbedding(e.target.value)} placeholder="qwen3-embedding:0.6b"/><small>مدل نصب‌شده روی 127.0.0.1 برای جستجوی معنایی اسناد و پاسخ‌های مصوب. با خالی گذاشتن، جستجوی واژه‌ای فعال می‌ماند.</small></label>}
        <><label className="form-field">آدرس IPv4 سرویس<input required dir="ltr" maxLength={15} value={localIp} disabled={busy} onChange={(event) => setLocalIp(event.target.value)} placeholder="192.168.1.10"/><small>نشانی شبکه خصوصی یا 127.0.0.1{provider === "OpenAICompatible" ? "؛ مسیر API برابر /v1 است." : ""}</small></label><label className="form-field">پورت سرویس<input required type="number" min={1} max={65535} dir="ltr" value={localPort} disabled={busy} onChange={(event) => setLocalPort(event.target.value)}/></label></>
        {(provider === "OpenAICompatible") && <label className="form-field">کلید API<input type="password" dir="ltr" maxLength={512} autoComplete="new-password" value={key} disabled={busy}  onChange={(event) => setKey(event.target.value)}/><small>{settings?.provider === provider && settings.hasApiKey && (settings.localIp === localIp && settings.localPort === Number(localPort)) ? "کلید ذخیره شده است؛ برای حفظ آن این کادر را خالی بگذارید." : "در صورت نیاز سرور، کلید را وارد کنید."}</small></label>}</div>
      <div className="dialog-actions"><button type="submit" className="button button-primary" disabled={busy}>ذخیره تنظیمات</button><button type="button" className="button button-secondary" disabled={busy || !settings?.provider} onClick={() => void test()}>آزمایش اتصال ذخیره‌شده</button><button type="button" className="button button-secondary" disabled={busy || !settings?.provider} onClick={() => void remove()}>حذف تنظیمات</button></div>
    </form></section> : null}
  </main>;
}
