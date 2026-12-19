"use client";

import { useEffect, useRef, useState } from "react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";
import { X } from "lucide-react";

type FileItem = { id: string; fileName: string; contentType: string; size: number; uploadedAt: string };
type Result = { items: FileItem[]; total: number };

export function KnowledgeFiles({ productId, onDraftCreated }: { productId: string; onDraftCreated: () => void }) {
  const [items, setItems] = useState<FileItem[]>([]); const [page, setPage] = useState(1); const [total, setTotal] = useState(0);
  const [language, setLanguage] = useState("fas+eng");
  const [includeImages, setIncludeImages] = useState(false);
  const [role, setRole] = useState<"loading" | "allowed" | "denied">("loading");
  const [file, setFile] = useState<File | null>(null); const [busy, setBusy] = useState(false); const [loading, setLoading] = useState(false); const [error, setError] = useState(""); const [message, setMessage] = useState(""); const [refresh, setRefresh] = useState(0);
  const input = useRef<HTMLInputElement>(null); const base = `/api/v1/products/${productId}/files`;
  const previewDialog = useRef<HTMLDialogElement>(null);
  const [preview, setPreview] = useState<{ file: FileItem; text: string; notice: string } | null>(null); const [draftTitle, setDraftTitle] = useState("");
  const previewOpen = preview !== null;
  useEffect(() => { const dialog = previewDialog.current; if (previewOpen) dialog?.showModal(); else dialog?.close(); return () => dialog?.close(); }, [previewOpen]);
  useEffect(() => { const controller = new AbortController(); apiFetch("/api/v1/auth/me", { signal: controller.signal }).then(async r => { if (!r.ok) throw new Error(); const user: { roles: string[] } = await r.json(); if (!controller.signal.aborted) setRole(user.roles.includes("Owner") || user.roles.includes("Admin") ? "allowed" : "denied"); }).catch(() => { if (!controller.signal.aborted) setRole("denied"); }); return () => controller.abort(); }, []);
  useEffect(() => {
    if (role !== "allowed") return;
    const controller = new AbortController();
    async function load() { setLoading(true); setError(""); try { const response = await apiFetch(`${base}?page=${page}&pageSize=10`, { signal: controller.signal }); if (!response.ok) throw new Error(); const data: Result = await response.json(); if (!controller.signal.aborted) { const last = Math.max(1, Math.ceil(data.total / 10)); if (page > last) { setPage(last); return; } setItems(data.items); setTotal(data.total); } } catch { if (!controller.signal.aborted) setError("دریافت فهرست فایل‌ها ممکن نشد."); } finally { if (!controller.signal.aborted) setLoading(false); } }
    void load(); return () => controller.abort();
  }, [base, page, refresh, role]);
  async function upload(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault(); if (!file || busy) return;
    if (file.size <= 0 || file.size > 10 * 1024 * 1024) { setError("حجم فایل باید حداکثر ۱۰ مگابایت باشد."); return; }
    setBusy(true); setError(""); setMessage("");
    try { const form = new FormData(); form.append("file", file); const response = await apiFetch(`${base}/`, { method: "POST", body: form }); if (!response.ok) { const result = await response.json().catch(() => null) as { error?: string } | null; setError(result?.error ?? (response.status === 413 ? "حجم فایل بیش از حد مجاز است." : "بارگذاری فایل انجام نشد.")); return; } setFile(null); if (input.current) input.current.value = ""; setPage(1); setRefresh(x => x + 1); setMessage("فایل ذخیره شد."); } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setBusy(false); }
  }
  async function download(item: FileItem) {
    if (busy) return; setBusy(true); setError("");
    try { const response = await apiFetch(`${base}/${item.id}`); if (!response.ok) throw new Error(); const blob = await response.blob(); const url = URL.createObjectURL(blob); const anchor = document.createElement("a"); anchor.href = url; anchor.download = item.fileName; document.body.appendChild(anchor); anchor.click(); anchor.remove(); window.setTimeout(() => URL.revokeObjectURL(url), 1000); } catch { setError("دریافت فایل ممکن نشد."); } finally { setBusy(false); }
  }
  async function remove(item: FileItem) {
    if (busy || !window.confirm(`فایل «${item.fileName}» حذف شود؟`)) return; setBusy(true); setError(""); setMessage("");
    try { const response = await apiFetch(`${base}/${item.id}`, { method: "DELETE" }); if (!response.ok) throw new Error(); setRefresh(x => x + 1); setMessage("فایل حذف شد."); } catch { setError("حذف فایل ممکن نشد."); } finally { setBusy(false); }
  }
  async function extract(item: FileItem, describe = false) {
    let page: number | undefined;
    if (describe && item.contentType === "application/pdf") {
      const raw = window.prompt("شماره صفحهٔ PDF برای بررسی تصویر و نمودار (۱ تا ۱۰۰)", "1");
      if (raw === null) return;
      page = Number(raw.replace(/[۰-۹٠-٩]/g,d=>String("۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩".indexOf(d)%10)));
      if (!Number.isInteger(page) || page < 1 || page > 100) {setError("شمارهٔ صفحه باید بین ۱ تا ۱۰۰ باشد.");return;}
    }
    const subject = page ? "تصویر کامل صفحهٔ " + page.toLocaleString("fa-IR") : "تصویر کامل فایل";
    if (describe && !window.confirm(subject+" به ارائه‌دهندهٔ هوش مصنوعی تنظیم‌شده ارسال می‌شود و ممکن است هزینه داشته باشد. ادامه می‌دهید؟")) return;
    if (busy) return; setBusy(true); setError(""); setMessage(""); setPreview(null);
    try { const response = await apiFetch(`${base}/${item.id}/${describe ? (page ? "describe?page=" + page : "describe") : "extract?" + new URLSearchParams({language, includeImages: String(includeImages)})}`, { method: "POST", headers: describe ? { "X-Ellam-Image-Confirmation": page ? item.id+"/"+page : item.id } : undefined }); if (!response.ok) { const body = await response.json().catch(() => null) as { error?: string; detail?: string } | null; setError(body?.error ?? body?.detail ?? "استخراج محتوا انجام نشد."); return; } const data: { text: string; notice: string } = await response.json(); setDraftTitle(item.fileName.slice(0, 200)); setPreview({ file: item, text: data.text, notice: data.notice }); } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setBusy(false); }
  }
  async function createDraft(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault(); if (!preview || busy) return; setBusy(true); setError(""); setMessage("");
    try { const response = await apiFetch(`${base}/${preview.file.id}/draft`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ title: draftTitle, content: preview.text }) }); if (!response.ok) { const body = await response.json().catch(() => null) as { error?: string } | null; setError(body?.error ?? "ثبت پیش‌نویس انجام نشد؛ وجود فایل و اطلاعات را بررسی کنید."); return; } setPreview(null); setMessage("پیش‌نویس ساخته شد؛ برای ورود به دانش قابل جست‌وجو، آن را در اسناد محصول بررسی و تأیید کنید."); onDraftCreated(); } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setBusy(false); }
  }
  if (role === "loading") return <p>در حال بررسی دسترسی فایل‌ها...</p>;
  if (role === "denied") return <section className="knowledge-entry"><h3>فایل‌های محصول</h3><p>مشاهده فایل‌ها فقط برای مالک و مدیر مجاز است.</p></section>;
  return <section className="knowledge-entry" style={{ marginTop: 24 }}><h3>فایل‌های محصول</h3><p>PDF، PNG، Word با پسوند DOCX و Excel با پسوند XLSX؛ حداکثر ۱۰ مگابایت. متن استخراج‌شده نیازمند بررسی و تأیید است؛ PDF و OCR تصویر به ابزار نصب‌شده روی سرور نیاز دارند.</p>
    <form className="knowledge-actions" onSubmit={event => void upload(event)}><label className="form-field">انتخاب فایل<input ref={input} type="file" accept=".pdf,.png,.docx,.xlsx" disabled={busy} onChange={event => setFile(event.target.files?.[0] ?? null)}/></label><button type="submit" className="button button-primary knowledge-action" disabled={!file || busy}>بارگذاری فایل</button></form>
    {error && !preview && <p className="form-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
    <fieldset disabled={busy} className="my-4 flex flex-wrap items-center gap-4">
      <label className="form-field">زبان تشخیص متن تصویر<select value={language} onChange={event => setLanguage(event.target.value)}>
        <option value="fas+eng">فارسی و انگلیسی</option><option value="fas">فقط فارسی</option><option value="eng">فقط انگلیسی</option>
      </select></label>
      <label><input type="checkbox" checked={includeImages} onChange={event=>setIncludeImages(event.target.checked)}/> تشخیص متن تصاویر در همهٔ صفحات PDF (حداکثر ۲۰ صفحه)</label>
      <small>برای اسناد فارسی، «فقط فارسی» را امتحان کنید. در حالت معمول فقط صفحات بدون متن با OCR خوانده می‌شوند.</small>
    </fieldset>
    {busy && <p role="status">در حال پردازش فایل…</p>}
    <div className="table-wrap"><table><thead><tr><th>نام فایل</th><th>حجم</th><th>تاریخ ثبت</th><th>عملیات</th></tr></thead><tbody>{!loading && items.map(item => <tr key={item.id}><td>{item.fileName}</td><td>{(item.size / 1024).toLocaleString("fa-IR", { maximumFractionDigits: 1 })} کیلوبایت</td><td>{new Date(item.uploadedAt).toLocaleString("fa-IR")}</td><td><div className="row-actions"><button type="button" className="button button-secondary knowledge-action" disabled={busy} onClick={() => void extract(item)}>استخراج متن</button>{(item.contentType === "image/png" || item.contentType === "application/pdf") && <button type="button" className="button button-secondary knowledge-action" disabled={busy} onClick={() => void extract(item, true)}>{item.contentType === "application/pdf" ? "تحلیل تصویری یک صفحه" : "تحلیل تصویر با هوش مصنوعی"}</button>}<button type="button" className="button button-secondary knowledge-action" disabled={busy} onClick={() => void download(item)}>دریافت</button><button type="button" className="button button-danger knowledge-action" disabled={busy} onClick={() => void remove(item)}>حذف</button></div></td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت فایل‌ها...</div> : !items.length && !error ? <div className="empty-state">فایلی ثبت نشده است.</div> : null}</div>
    {!loading && !error && <Pagination page={page} pageSize={10} total={total} onPageChange={setPage}/>}
    <dialog ref={previewDialog} className="record-dialog" aria-labelledby="file-preview-title" onCancel={event => { event.preventDefault(); if (!busy) setPreview(null); }}><form onSubmit={event => void createDraft(event)}><div className="dialog-header"><div><h2 id="file-preview-title">بازبینی متن استخراج‌شده</h2><p>{preview?.file.fileName} · {preview?.notice}</p></div><button type="button" className="icon-button" disabled={busy} onClick={() => setPreview(null)} aria-label="بستن"><X size={20}/></button></div><fieldset className="record-fieldset" disabled={busy}><div className="dialog-fields"><label className="form-field">عنوان سند<input required maxLength={200} value={draftTitle} onChange={event => setDraftTitle(event.target.value)}/></label><label className="form-field" style={{ gridColumn: "1 / -1" }}>متن قابل ویرایش<textarea required maxLength={50000} rows={12} value={preview?.text ?? ""} onChange={event => { const text = event.target.value; setPreview(current => current ? { ...current, text } : current); }}/></label></div></fieldset>{error && <p className="form-error" role="alert">{error}</p>}<div className="dialog-actions"><button type="button" className="button button-secondary" disabled={busy} onClick={() => setPreview(null)}>انصراف</button><button type="submit" className="button button-primary" disabled={busy || !preview}>{busy ? "در حال ثبت..." : "ثبت پیش‌نویس"}</button></div></form></dialog>
  </section>;
}
