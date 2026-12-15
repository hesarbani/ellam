"use client";

import { useState } from "react";
import { apiFetch } from "@/lib/api";
import { BusinessCategoryPicker } from "@/components/business-category-picker";

export type DiscoveryPreview = {
  sourceUrl: string; title: string; phones: string[]; category: string | null;
  businessName?: string | null; address?: string | null; website?: string | null;
  email?: string | null; imageUrl?: string | null; latitude?: number | null; longitude?: number | null;
};

export function DiscoverySave({ sourceId, result }: { sourceId: string; result: DiscoveryPreview }) {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState(result.businessName || result.title.slice(0, 150));
  const [phone, setPhone] = useState(result.phones[0] || "");
  const [city, setCity] = useState(""); const [address, setAddress] = useState(result.address || "");
  const [website, setWebsite] = useState(result.website || ""); const [email, setEmail] = useState(result.email || "");
  const [imageUrl, setImageUrl] = useState(result.imageUrl || ""); const [description, setDescription] = useState("");
  const [latitude, setLatitude] = useState(result.latitude?.toString() ?? ""); const [longitude, setLongitude] = useState(result.longitude?.toString() ?? "");
  const [partyType, setPartyType] = useState(""); const [categoryId, setCategoryId] = useState<string | null>(null); const [categoryName, setCategoryName] = useState("");
  const [busy, setBusy] = useState(false); const [message, setMessage] = useState(""); const [error, setError] = useState("");
  async function save() {
    if (busy) return;
    if (!name.trim()) { setError("نام کسب‌وکار را وارد کنید."); return; }
    const lat = latitude.trim() ? Number(latitude) : null, lon = longitude.trim() ? Number(longitude) : null;
    if ((lat === null) !== (lon === null) || (lat !== null && (!Number.isFinite(lat) || Math.abs(lat) > 90)) || (lon !== null && (!Number.isFinite(lon) || Math.abs(lon) > 180))) { setError("عرض و طول جغرافیایی معتبر را هر دو وارد کنید."); return; }
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(`/api/v1/sources/${sourceId}/discoveries`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ url: result.sourceUrl, name: name.trim(), phone: phone.trim(), city: city.trim(), categoryId, partyType: partyType || null, address: address.trim(), website: website.trim(), email: email.trim(), imageUrl: imageUrl.trim(), latitude: lat, longitude: lon, description: description.trim() }) });
      const body: { created?: boolean; error?: string; detail?: string } = await response.json().catch(() => ({}));
      if (!response.ok) { setError(body.error ?? body.detail ?? "ذخیره انجام نشد؛ اطلاعات و دسترسی را بررسی کنید."); return; }
      setMessage(body.created ? "کسب‌وکار با نشانی منبع ذخیره شد. اجازه تماس جداگانه بررسی می‌شود." : "این صفحه قبلاً ثبت شده است؛ اطلاعات قبلی بازنویسی نشد.");
    } catch { setError("اتصال به سرور برقرار نشد."); } finally { setBusy(false); }
  }
  return <div className="knowledge-entry" style={{ marginTop: 12 }}>
    {!open ? <button type="button" className="button button-primary knowledge-action" onClick={() => setOpen(true)}>بررسی و ثبت کسب‌وکار</button> : <>
      <h4>بررسی اطلاعات پیش از ثبت</h4><p>اطلاعات استخراج‌شده ممکن است اشتباه باشند؛ مقادیر نامعلوم را خالی بگذارید. نشانی تصویر به‌صورت لینک ذخیره می‌شود.</p>
      <div className="dialog-fields">
        <label className="form-field">نام کسب‌وکار<input maxLength={150} value={name} onChange={e => setName(e.target.value)} disabled={busy}/></label>
        <label className="form-field">نوع شخص<select value={partyType} onChange={e => setPartyType(e.target.value)} disabled={busy}><option value="">نامشخص</option><option value="Natural">حقیقی</option><option value="Legal">حقوقی</option></select></label>
        <div className="form-field">دسته کسب‌وکار<BusinessCategoryPicker value={categoryId} selectedName={categoryName} onChange={(id, label) => { setCategoryId(id); setCategoryName(label); }} disabled={busy}/></div>
        <label className="form-field">شماره تماس<input dir="ltr" maxLength={50} value={phone} onChange={e => setPhone(e.target.value)} disabled={busy}/>{result.phones.length > 1 && <select value={phone} onChange={e => setPhone(e.target.value)} disabled={busy}><option value="">انتخاب شماره مشاهده‌شده</option>{result.phones.map(p => <option key={p} value={p}>{p}</option>)}</select>}</label>
        <label className="form-field">شهر<input maxLength={100} value={city} onChange={e => setCity(e.target.value)} disabled={busy}/></label>
        <label className="form-field">نشانی<input maxLength={1000} value={address} onChange={e => setAddress(e.target.value)} disabled={busy}/></label>
        <label className="form-field">وب‌سایت<input dir="ltr" maxLength={1000} value={website} onChange={e => setWebsite(e.target.value)} disabled={busy}/></label>
        <label className="form-field">ایمیل<input dir="ltr" maxLength={254} value={email} onChange={e => setEmail(e.target.value)} disabled={busy}/></label>
        <label className="form-field">عرض جغرافیایی<input dir="ltr" inputMode="decimal" value={latitude} onChange={e => setLatitude(e.target.value)} disabled={busy}/></label>
        <label className="form-field">طول جغرافیایی<input dir="ltr" inputMode="decimal" value={longitude} onChange={e => setLongitude(e.target.value)} disabled={busy}/></label>
        <label className="form-field">نشانی تصویر<input dir="ltr" maxLength={1000} value={imageUrl} onChange={e => setImageUrl(e.target.value)} disabled={busy}/></label>
        <label className="form-field">توضیحات<input maxLength={2000} value={description} onChange={e => setDescription(e.target.value)} disabled={busy}/></label>
      </div>
      {error && <p className="form-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
      <button type="button" className="button button-primary knowledge-action" disabled={busy} onClick={() => void save()}>{busy ? "در حال ذخیره..." : "ذخیره کسب‌وکار"}</button>
    </>}
  </div>;
}
