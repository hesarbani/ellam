"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { Bot, Braces, Clock3, FileSearch, Globe2, KeyRound, Layers3, X } from "lucide-react";
import { Pagination } from "@/components/pagination";
import { SourceAiAutomation } from "@/components/source-ai-automation";
import { SourceStructureAi } from "@/components/source-structure-ai";
import { SourceAccessSettings } from "@/components/source-access-settings";
import { SourceCrawlSchedule } from "@/components/source-crawl-schedule";
import { apiFetch } from "@/lib/api";

type Profile = { id: string; version: number; sourceRevision: number; rulesJson: string; isActive: boolean; createdAt: string; approvedAt: string | null };
type Page = { items: Profile[]; totalCount: number; page: number; pageSize: number };
type Suggestion = { key: string; value: string; evidence: string };
const initialRules = '{\n  "schemaVersion": 1,\n  "pageTypes": [],\n  "fields": []\n}';

export function WebsiteProfileDialog({ source, onClose }: { source: { id: string; name: string; baseUrl: string }; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [page, setPage] = useState(1);
  const [result, setResult] = useState<Page | null>(null);
  const [rules, setRules] = useState(initialRules);
  const [viewed, setViewed] = useState<Profile | null>(null);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const [loading, setLoading] = useState(true);
  const [analysisUrl, setAnalysisUrl] = useState(source.baseUrl);
  const [allowExternalTransfer, setAllowExternalTransfer] = useState(false);
  const [suggestions, setSuggestions] = useState<Suggestion[] | null>(null);
  const [suggestionsPage, setSuggestionsPage] = useState(1);
  const [activeTab, setActiveTab] = useState<"structure" | "business" | "profiles" | "manual" | "access" | "schedule">("structure");
  const isDivar = (() => { try { return new URL(source.baseUrl).hostname === "divar.ir"; } catch { return false; } })();
  const reprocessRequest = useRef<{ profileId: string; id: string } | null>(null);
  const base = `/api/v1/sources/${source.id}/website-profiles`;

  useEffect(() => { const node = dialog.current; node?.showModal(); return () => node?.close(); }, []);
  const load = useCallback(async (signal?: AbortSignal) => {
    try {
      const response = await apiFetch(`${base}?page=${page}&pageSize=10`, { signal });
      if (!response.ok) throw new Error(response.status === 403 ? "فقط مالک یا مدیر به پروفایل سایت دسترسی دارد." : response.status === 401 ? "نشست شما منقضی شده است." : "دریافت نسخه‌ها ممکن نشد.");
      const data: Page = await response.json();
      if (!signal?.aborted) { setResult(data); setError(""); }
    } catch (reason) { if (!signal?.aborted) setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { if (!signal?.aborted) setLoading(false); }
  }, [base, page]);
  useEffect(() => { const controller = new AbortController(); const timer = window.setTimeout(() => void load(controller.signal), 0); return () => { window.clearTimeout(timer); controller.abort(); }; }, [load]);

  async function submit(path: string, body?: unknown) {
    if (busy) return;
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(`${base}${path}`, { method: "POST", ...(body ? { headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) } : {}) });
      if (!response.ok) {
        const detail = await response.json().catch(() => null);
        throw new Error(response.status === 403 ? "نقش شما مجوز این عملیات را ندارد." : response.status === 401 ? "نشست شما منقضی شده است." : detail?.error ?? "عملیات انجام نشد.");
      }
      setMessage(path ? "نسخه انتخاب‌شده تأیید شد." : "پیش‌نویس ثبت شد.");
      if (page !== 1) setPage(1); else await load();
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }

  async function reprocess(profileId: string) {
    if (busy) return;
    if (reprocessRequest.current?.profileId !== profileId) reprocessRequest.current = { profileId, id: crypto.randomUUID() };
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(`${base}/${encodeURIComponent(profileId)}/reprocess`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ requestId: reprocessRequest.current.id }),
      });
      if (!response.ok) {
        const detail = await response.json().catch(() => null);
        throw new Error(detail?.error || "شروع بازپردازش صفحات ممکن نشد.");
      }
      reprocessRequest.current = null;
      setMessage("بازپردازش صفحات قبلی در صف قرار گرفت؛ وضعیت آن را در فهرست خزش‌های منبع بررسی کنید.");
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }

  async function analyzePage() {
    if (busy) return;
    setBusy(true); setError(""); setMessage(""); setSuggestions(null);
    try {
      const response = await apiFetch(`${base}/analyze-page`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ url: analysisUrl.trim(), allowExternalTransfer }) });
      if (!response.ok) {
        const detail = await response.json().catch(() => null);
        throw new Error(detail?.error ?? detail?.detail ?? "تحلیل صفحه انجام نشد.");
      }
      const data: { suggestions: Suggestion[] } = await response.json();
      setSuggestionsPage(1); setSuggestions(data.suggestions);
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }

  const tabs = [
    { id: "access" as const, label: "روش دسترسی", icon: KeyRound },
    ...(isDivar ? [{ id: "schedule" as const, label: "خزش دوره‌ای", icon: Clock3 }] : []),
    { id: "structure" as const, label: "ساختار سایت", icon: Layers3 },
    { id: "business" as const, label: "تحلیل کسب‌وکار", icon: Bot },
    { id: "profiles" as const, label: "نسخه‌های پروفایل", icon: Braces },
    { id: "manual" as const, label: "تحلیل یک صفحه", icon: FileSearch },
  ];
  return <dialog ref={dialog} className="record-dialog website-profile-dialog" aria-labelledby="website-profile-title" onCancel={(event) => { event.preventDefault(); if (!busy) onClose(); }}>
    <div className="website-profile-header">
      <div className="website-profile-heading"><span className="website-profile-icon"><Globe2 size={22}/></span><div><h2 id="website-profile-title">پروفایل سایت</h2><p>{source.name} <span aria-hidden="true">·</span> <span dir="ltr">{source.baseUrl}</span></p></div></div>
      <button type="button" className="icon-button" onClick={onClose} disabled={busy} aria-label="بستن"><X size={20}/></button>
    </div>
    <nav className="website-profile-tabs" aria-label="بخش‌های پروفایل سایت">{tabs.map(({ id, label, icon: Icon }) => <button key={id} type="button" className={activeTab === id ? "is-active" : ""} aria-current={activeTab === id ? "page" : undefined} onClick={() => setActiveTab(id)}><Icon size={16}/>{label}</button>)}</nav>
    <div className="website-profile-content">
    {activeTab === "access" && <div className="website-profile-section"><SourceAccessSettings sourceId={source.id} sourceUrl={source.baseUrl} /></div>}
    {activeTab === "schedule" && <div className="website-profile-section"><SourceCrawlSchedule sourceId={source.id} /></div>}
    <div hidden={activeTab !== "structure"} className="website-profile-section"><SourceStructureAi sourceId={source.id} active={activeTab === "structure"} /></div>
    <div hidden={activeTab !== "business"} className="website-profile-section"><SourceAiAutomation sourceId={source.id} /></div>
    <div hidden={activeTab !== "manual"} className="website-profile-section">
    <div className="website-profile-section-heading"><h3>تحلیل یک صفحه</h3><p>یک نشانی مشخص را برای دریافت پیشنهادهای دارای شاهد بررسی کنید.</p></div>
    <form onSubmit={(event) => { event.preventDefault(); void analyzePage(); }}>
      <div className="dialog-fields"><label className="form-field">نشانی صفحه برای پیش‌نمایش تحلیل هوشمند<input type="url" dir="ltr" value={analysisUrl} onChange={(event) => setAnalysisUrl(event.target.value)} required /></label></div>
      <label><input type="checkbox" checked={allowExternalTransfer} onChange={(event) => setAllowExternalTransfer(event.target.checked)} /> انتقال متن این صفحه به سرویس هوش مصنوعی خارجی را می‌پذیرم.</label>
      <p>پیشنهادها با شاهد نمایش داده می‌شوند و خودکار ذخیره یا به قواعد خزش تبدیل نمی‌شوند. برای هوش مصنوعی محلی، رضایت انتقال خارجی لازم نیست.</p>
      <div className="dialog-actions"><button type="submit" className="button button-secondary" disabled={busy}>{busy ? "در حال پردازش..." : "تحلیل صفحه"}</button></div>
    </form>
    {suggestions && <><div className="table-wrap"><table><thead><tr><th>ویژگی</th><th>مقدار پیشنهادی</th><th>شاهد در صفحه</th></tr></thead><tbody>{suggestions.slice((suggestionsPage - 1) * 10, suggestionsPage * 10).map((item, index) => <tr key={`${item.key}-${index}`}><td>{item.key}</td><td>{item.value}</td><td>{item.evidence}</td></tr>)}</tbody></table>{suggestions.length === 0 && <div className="empty-state">پیشنهادی با شاهد معتبر پیدا نشد.</div>}</div>{suggestions.length > 0 && <Pagination page={suggestionsPage} pageSize={10} total={suggestions.length} onPageChange={setSuggestionsPage} />}</>}
    </div>
    <div hidden={activeTab !== "profiles"} className="website-profile-section">
    <div className="website-profile-section-heading"><h3>نسخه‌های پروفایل</h3><p>قواعد استخراج را بررسی، تأیید یا به نسخه قبلی بازگردانید.</p></div>
    <div className="notice">نسخه تأییدشده برای خزش‌های بعدی استفاده می‌شود. برای بررسی دوباره صفحات قبلی، بازپردازش نسخه فعال را شروع کنید.</div>
    <details className="website-profile-editor"><summary>ثبت قواعد جدید به‌صورت دستی</summary>
    <form onSubmit={(event) => { event.preventDefault(); try { JSON.parse(rules); } catch { setError("قواعد باید JSON معتبر باشند."); return; } void submit("", { rulesJson: rules }); }}>
      <div className="dialog-fields"><label className="form-field">قواعد JSON پیش‌نویس<textarea dir="ltr" rows={8} maxLength={32000} value={rules} onChange={(event) => setRules(event.target.value)} required /></label></div>
      <p>ساختار مجاز: schemaVersion برابر ۱، آرایه pageTypes و آرایه fields. تنظیم قواعد نیازمند آشنایی فنی است.</p>
      <div className="dialog-actions"><button type="submit" className="button button-primary" disabled={busy}>ثبت پیش‌نویس</button></div>
    </form>
    </details>
    {error && <p className="form-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
    <div className="table-wrap"><table><thead><tr><th>نسخه</th><th>بازبینی منبع</th><th>وضعیت</th><th>تاریخ ثبت</th><th>عملیات</th></tr></thead><tbody>{result?.items.map((item) => <tr key={item.id}><td>{item.version.toLocaleString("fa-IR")}</td><td>{item.sourceRevision.toLocaleString("fa-IR")}</td><td>{item.isActive ? "تأییدشده" : "غیرفعال / پیش‌نویس"}</td><td>{new Date(item.createdAt).toLocaleString("fa-IR")}</td><td><div className="row-actions"><button type="button" className="button" onClick={() => setViewed(item)}>مشاهده JSON</button><button type="button" className="button" disabled={busy || item.isActive} onClick={() => void submit(`/${item.id}/approve`)}>تأیید / بازگشت</button>{item.isActive && <button type="button" className="button" disabled={busy} onClick={() => void reprocess(item.id)}>بازپردازش صفحات قبلی</button>}</div></td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !result?.items.length ? <div className="empty-state">نسخه‌ای ثبت نشده است.</div> : null}</div>
    {result && <Pagination page={result.page} pageSize={result.pageSize} total={result.totalCount} onPageChange={(next) => { setLoading(true); setPage(next); }}/>}
    {viewed && <section><h3>قواعد نسخه {viewed.version.toLocaleString("fa-IR")}</h3><pre dir="ltr" style={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{viewed.rulesJson}</pre><button type="button" className="button" onClick={() => { setRules(viewed.rulesJson); setViewed(null); }}>استفاده در پیش‌نویس</button></section>}
    </div>
    {activeTab !== "profiles" && <>{error && <p className="form-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}</>}
    </div>
    <div className="dialog-actions"><button type="button" className="button button-secondary" onClick={onClose} disabled={busy}>بستن</button></div>
  </dialog>;
}
