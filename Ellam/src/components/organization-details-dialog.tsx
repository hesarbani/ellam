"use client";

import { useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import { apiFetch } from "@/lib/api";
import { OrganizationPhoneList } from "@/components/organization-phone-list";
import { OrganizationDuplicateCandidates } from "@/components/organization-duplicate-candidates";

type OrganizationDetails = {
  name: string; category?: string | null; city?: string | null; businessPhone?: string | null;
  sourceId?: string | null; sourceUrl?: string | null; sourceObservedAt?: string | null; partyType?: string | null;
  website?: string | null; email?: string | null; address?: string | null;
  latitude?: number | null; longitude?: number | null; imageUrl?: string | null; description?: string | null;
};
const suggestionLabels: Record<string, string> = { name: "نام", phone: "شماره تماس", email: "ایمیل", website: "وب‌سایت", address: "نشانی", city: "شهر", description: "توضیحات", category: "دسته", latitude: "عرض جغرافیایی", longitude: "طول جغرافیایی", imageUrl: "تصویر" };

function SafeLink({ value }: { value?: string | null }) {
  if (!value) return <>ثبت نشده</>;
  let href: string | undefined;
  try {
    const url = new URL(value);
    if (url.protocol === "https:" || url.protocol === "http:")
      href = url.href;
  } catch { /* Invalid addresses remain text, not clickable links. */ }
  if (href) return <a href={href} target="_blank" rel="noopener noreferrer" dir="ltr" style={{ overflowWrap: "anywhere" }}>{value}</a>;
  return <span dir="ltr" style={{ overflowWrap: "anywhere" }}>{value}</span>;
}

export function OrganizationDetailsDialog({ id, categoryName, onClose, onRefreshed }: { id: string; categoryName?: string | null; onClose: () => void; onRefreshed: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [item, setItem] = useState<OrganizationDetails | null>(null);
  const [error, setError] = useState("");
  const [refreshing, setRefreshing] = useState(false);
  const [phoneRefreshVersion, setPhoneRefreshVersion] = useState(0);
  const [message, setMessage] = useState("");
  const [analyzing, setAnalyzing] = useState(false);
  const [allowExternalTransfer, setAllowExternalTransfer] = useState(false);
  const [suggestions, setSuggestions] = useState<{key: string; value: string; evidence: string}[] | null>(null);
  useEffect(() => {
    const node = dialog.current; node?.showModal();
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await apiFetch(`/api/v1/organizations/${encodeURIComponent(id)}`, { signal: controller.signal });
        if (!response.ok) throw new Error();
        const data = await response.json() as OrganizationDetails;
        if (!controller.signal.aborted) setItem(data);
      } catch { if (!controller.signal.aborted) setError("دریافت جزئیات کسب‌وکار ممکن نشد."); }
    })();
    return () => { controller.abort(); node?.close(); };
  }, [id]);
  async function refresh() {
    setRefreshing(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(`/api/v1/organizations/${encodeURIComponent(id)}/refresh-from-source`, { method: "POST" });
      if (!response.ok) {
        setError(response.status === 403 ? "نقش شما مجوز بازخوانی ندارد." : response.status === 409 ? "منبع این رکورد برای بازخوانی معتبر یا تأییدشده نیست." : response.status === 422 ? "صفحه منبع به‌عنوان جزئیات این کسب‌وکار شناسایی نشد." : response.status === 503 ? "عامل دریافت اطلاعات در دسترس نیست؛ دوباره تلاش کنید." : response.status === 401 ? "نشست منقضی شده؛ دوباره وارد شوید." : "بازخوانی اطلاعات انجام نشد.");
        return;
      }
      setItem(await response.json() as OrganizationDetails);
      setPhoneRefreshVersion((version) => version + 1);
      setMessage("بازخوانی اطلاعات از منبع انجام شد.");
      onRefreshed();
    } catch { setError("اتصال به سرور برای بازخوانی برقرار نشد."); }
    finally { setRefreshing(false); }
  }
  async function analyze() {
    setAnalyzing(true); setError(""); setMessage(""); setSuggestions(null);
    try {
      const response = await apiFetch(`/api/v1/organizations/${encodeURIComponent(id)}/ai-analysis-preview`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ allowExternalTransfer }) });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        setError(body?.detail || body?.error || (response.status === 409 ? "منبع یا تنظیمات تحلیل معتبر نیست؛ برای ارائه‌دهنده خارجی، اجازه انتقال محتوا لازم است." : "تحلیل صفحه انجام نشد؛ تنظیمات هوش مصنوعی و دسترسی به منبع را بررسی کنید."));
        return;
      }
      const data = await response.json() as { suggestions: {key: string; value: string; evidence: string}[] };
      setSuggestions(data.suggestions);
    } catch { setError("اتصال به سرور برای تحلیل برقرار نشد."); }
    finally { setAnalyzing(false); }
  }
  const fields = item ? [
    ["دسته کسب‌وکار", categoryName || item.category], ["نوع شخص", item.partyType === "Natural" ? "حقیقی" : item.partyType === "Legal" ? "حقوقی" : null],
    ["شهر", item.city], ["شماره تجاری", item.businessPhone], ["وب‌سایت", <SafeLink key="website" value={item.website}/>],
    ["ایمیل", item.email], ["نشانی", item.address],
    ["موقعیت جغرافیایی", item.latitude != null && item.longitude != null ? `${item.latitude}, ${item.longitude}` : null],
    ["نشانی تصویر", <SafeLink key="image" value={item.imageUrl}/>], ["توضیحات", item.description],
    ["صفحه منبع", <SafeLink key="source" value={item.sourceUrl}/>],
    ["زمان مشاهده منبع", item.sourceObservedAt && !Number.isNaN(Date.parse(item.sourceObservedAt)) ? new Date(item.sourceObservedAt).toLocaleString("fa-IR") : null],
  ] : [];
  return <dialog ref={dialog} className="record-dialog" aria-labelledby="organization-details-title" onCancel={(event) => { event.preventDefault(); onClose(); }}>
    <div className="dialog-header"><div><h2 id="organization-details-title">{item ? `جزئیات ${item.name}` : "جزئیات کسب‌وکار"}</h2><p>اطلاعات ثبت‌شده در پایگاه داده</p></div><button type="button" className="icon-button" aria-label="بستن" onClick={onClose}><X size={20}/></button></div>
    {error && <p className="form-error" role="alert">{error}</p>}{message && <p className="dialog-fields" role="status">{message}</p>}
    {!item ? !error && <p className="dialog-fields" role="status">در حال دریافت اطلاعات...</p> : <dl className="dialog-fields">{fields.map(([label, value]) => <div className="form-field" key={String(label)}><dt><strong>{label}</strong></dt><dd style={{ margin: 0, overflowWrap: "anywhere" }}>{value || "ثبت نشده"}</dd></div>)}</dl>}
    {item && <OrganizationPhoneList id={id} refreshVersion={phoneRefreshVersion}/>}
    {item && <OrganizationDuplicateCandidates id={id} refreshVersion={phoneRefreshVersion}/>}
    {item?.sourceId && item.sourceUrl && <div className="dialog-fields"><label><input type="checkbox" checked={allowExternalTransfer} onChange={(event) => setAllowExternalTransfer(event.target.checked)}/> انتقال محتوای صفحه به ارائه‌دهنده خارجی هوش مصنوعی را می‌پذیرم</label><button type="button" className="button button-secondary" disabled={analyzing || refreshing} onClick={() => void analyze()}>{analyzing ? "در حال تحلیل..." : "تحلیل صفحه با هوش مصنوعی"}</button><p>پیشنهادها فقط پیش‌نمایش هستند و پیش از ثبت به بررسی نیاز دارند.</p>{suggestions && (suggestions.length ? <ul>{suggestions.map((suggestion) => <li key={suggestion.key}><strong>{suggestionLabels[suggestion.key] || suggestion.key}: </strong>{suggestion.value}<br/><small>شاهد: {suggestion.evidence}</small></li>)}</ul> : <p>پیشنهادی با شاهد معتبر پیدا نشد.</p>)}</div>}
    <div className="dialog-footer">{item?.sourceId && item.sourceUrl && <button type="button" className="button button-primary" disabled={refreshing || analyzing} onClick={() => void refresh()}>{refreshing ? "در حال بازخوانی..." : "بازخوانی از منبع"}</button>}<button type="button" className="button" onClick={onClose}>بستن</button></div>
  </dialog>;
}
