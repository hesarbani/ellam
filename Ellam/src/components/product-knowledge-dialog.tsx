"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import { apiFetch } from "@/lib/api";

type KnowledgeField = { key: string; label: string; question: string; value: string | null; source: string | null; status: string; revision: number };
type Knowledge = { productId: string; fields: KnowledgeField[] };
const statuses: Record<string, string> = { Missing: "نامشخص", Suggested: "پیشنهاد در انتظار بررسی", Confirmed: "تأییدشده" };
const sources: Record<string, string> = { User: "کاربر", AI: "هوش مصنوعی" };

export function ProductKnowledgeDialog({ productId, productName, onClose }: { productId: string; productName: string; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const nextField = useRef<string | null>(null);
  const [fields, setFields] = useState<KnowledgeField[]>([]);
  const fieldsRef = useRef<KnowledgeField[]>([]);
  const draftRevisions = useRef<Record<string, number>>({});
  const [conflicts, setConflicts] = useState<Record<string, boolean>>({});
  const [answers, setAnswers] = useState<Record<string, string>>({});
  const [canEdit, setCanEdit] = useState(false);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState<string | null>(null);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const [allowAnalysis, setAllowAnalysis] = useState(false);
  const [questionMode, setQuestionMode] = useState<"default" | "ai">("default");
  const shownFields = fields.filter((field) => questionMode === "ai" ? field.key.startsWith("ai_") : !field.key.startsWith("ai_"));
  const load = useCallback(async (signal?: AbortSignal) => {
    setLoading(true); setError("");
    try {
      const response = await apiFetch(`/api/v1/products/${productId}/knowledge`, { signal });
      if (!response.ok) throw new Error();
      const data: Knowledge = await response.json();
      if (signal?.aborted) return;
      setFields(data.fields);
      setAnswers((current) => Object.fromEntries(data.fields.map((field) => {
        const previous = fieldsRef.current.find((item) => item.key === field.key);
        const draft = current[field.key];
        return [field.key, previous && draft !== undefined && draft.trim() !== (previous.value ?? "") ? draft : field.value ?? ""];
      })));
    } catch { if (!signal?.aborted) { setFields([]); setError("دریافت اطلاعات محصول ممکن نشد؛ نشست و دسترسی خود را بررسی کنید."); } }
    finally { if (!signal?.aborted) setLoading(false); }
  }, [productId]);
  useEffect(() => { fieldsRef.current = fields; }, [fields]);
  useEffect(() => { const node = dialog.current; node?.showModal(); return () => node?.close(); }, []);
  useEffect(() => {
    if (saving || !nextField.current) return;
    const input = document.getElementById(`knowledge-${nextField.current}`);
    nextField.current = null;
    if (input instanceof HTMLInputElement && dialog.current?.contains(input)) {
      input.focus({ preventScroll: true });
      input.scrollIntoView({ behavior: "smooth", block: "nearest" });
    }
  }, [saving, fields]);
  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(() => { void load(controller.signal); }, 0);
    apiFetch("/api/v1/auth/me", { signal: controller.signal }).then(async (response) => {
      if (!response.ok) return;
      const user: { roles: string[] } = await response.json();
      if (!controller.signal.aborted) setCanEdit(user.roles.includes("Owner") || user.roles.includes("Admin"));
    }).catch(() => {});
    return () => { window.clearTimeout(timer); controller.abort(); };
  }, [load]);
  async function save(field: KnowledgeField) {
    if (saving) return;
    const value = (answers[field.key] ?? "").trim();
    if (!value) { setError("برای ثبت پاسخ، مقدار را وارد کنید."); return; }
    setSaving(field.key); setError(""); setMessage("");
    try {
      const response = await apiFetch(`/api/v1/products/${productId}/knowledge/${encodeURIComponent(field.key)}`, {
        method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ value, revision: draftRevisions.current[field.key] ?? field.revision }),
      });
      if (!response.ok) {
        if (response.status === 409) {
          await load();
          setConflicts((current) => ({ ...current, [field.key]: true }));
          setError("این پاسخ هم‌زمان تغییر کرده است؛ نسخه فعلی را بررسی و درباره پیش‌نویس تصمیم بگیرید.");
        } else setError(response.status === 403 ? "نقش شما مجوز ثبت پاسخ را ندارد." : "ثبت پاسخ انجام نشد؛ اطلاعات و نشست خود را بررسی کنید.");
        return;
      }
      const saved: KnowledgeField = await response.json();
      delete draftRevisions.current[field.key];
      setConflicts((current) => { const next = { ...current }; delete next[field.key]; return next; });
      setFields((current) => current.map((item) => item.key === saved.key ? saved : item));
      setAnswers((current) => ({ ...current, [saved.key]: saved.value ?? "" }));
      const index = shownFields.findIndex((item) => item.key === field.key);
      nextField.current = index >= 0 ? shownFields[index + 1]?.key ?? null : null;
      setMessage("پاسخ ثبت و تأیید شد.");
    } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setSaving(null); }
  }
  async function generateQuestions() {
    if (saving || !allowAnalysis) return;
    setSaving("questions"); setError(""); setMessage("");
    try {
      const response = await apiFetch(`/api/v1/products/${productId}/knowledge/questions/generate`, { method: "POST" });
      if (!response.ok) { setError(response.status === 409 ? "اطلاعات محصول تغییر کرده یا محدودیت تعداد سؤال تکمیل شده است." : response.status === 504 ? "مدل در زمان مجاز پاسخ نداد. مدل کوچک‌تر را انتخاب کنید یا توان سخت‌افزار را بررسی کنید." : "تولید سؤال انجام نشد؛ اتصال و مدل هوش مصنوعی را بررسی کنید."); return; }
      const data: Knowledge = await response.json();
      setFields(data.fields);
      setAnswers((current) => Object.fromEntries(data.fields.map((field) => {
        const previous = fields.find((item) => item.key === field.key);
        const draft = current[field.key];
        return [field.key, previous && draft !== undefined && draft.trim() !== (previous.value ?? "") ? draft : field.value ?? ""];
      })));
      setQuestionMode("ai"); setMessage("سؤال‌های پیشنهادی ایجاد شدند؛ پیش از پاسخ بررسی‌شان کنید."); setAllowAnalysis(false);
    } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setSaving(null); }
  }
  async function analyze() {
    if (saving || !allowAnalysis) return;
    setSaving("analysis"); setError(""); setMessage("");
    try {
      const response = await apiFetch(`/api/v1/products/${productId}/knowledge/analyze`, { method: "POST" });
      if (!response.ok) {
        setError(response.status === 409 ? "اطلاعات محصول هم‌زمان تغییر کرد؛ دوباره دریافت و بررسی کنید." : response.status === 403 ? "نقش شما مجوز تحلیل را ندارد." : response.status === 503 ? "تحلیل در دسترس نیست؛ تنظیمات و دسترسی سرویس هوش مصنوعی را بررسی کنید." : "تحلیل انجام نشد؛ نشست و اتصال را بررسی کنید.");
        return;
      }
      const data: Knowledge = await response.json();
      setFields(data.fields);
      setAnswers((current) => Object.fromEntries(data.fields.map((field) => {
        const previous = fields.find((item) => item.key === field.key);
        const draft = current[field.key];
        return [field.key, previous && draft !== undefined && draft.trim() !== (previous.value ?? "") ? draft : field.value ?? ""];
      })));
      setMessage("تحلیل انجام شد؛ پیشنهادها را پیش از استفاده بررسی و تأیید کنید.");
      setAllowAnalysis(false);
    } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setSaving(null); }
  }
  async function deleteQuestion(field: KnowledgeField) {
    if (saving || !field.key.startsWith("ai_")) return;
    const hasAnswer = field.status !== "Missing" || !!answers[field.key]?.trim();
    if (!window.confirm(hasAnswer ? "این سؤال و پاسخ ثبت‌شده یا پیش‌نویس آن حذف می‌شوند. ادامه می‌دهید؟" : "این سؤال حذف شود؟")) return;
    setSaving(field.key); setError(""); setMessage("");
    try {
      const response = await apiFetch(`/api/v1/products/${productId}/knowledge/questions/${field.key.slice(3)}?revision=${field.revision}`, { method: "DELETE" });
      if (!response.ok) { setError(response.status === 409 ? "سؤال یا پاسخ تغییر کرده است؛ ابتدا اطلاعات را دوباره دریافت کنید." : "حذف سؤال انجام نشد؛ نشست و دسترسی را بررسی کنید."); return; }
      delete draftRevisions.current[field.key];
      setFields((current) => current.filter((item) => item.key !== field.key));
      setAnswers((current) => { const next = { ...current }; delete next[field.key]; return next; });
      setConflicts((current) => { const next = { ...current }; delete next[field.key]; return next; });
      setMessage("سؤال و پاسخ مرتبط حذف شدند.");
    } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setSaving(null); }
  }
  function startFromFirstQuestion() {
    const first = shownFields[0];
    if (!first) return;
    const input = document.getElementById(`knowledge-${first.key}`);
    if (input instanceof HTMLInputElement && dialog.current?.contains(input)) { input.focus({ preventScroll: true }); input.scrollIntoView({ behavior: "smooth", block: "nearest" }); }
  }
  return <dialog ref={dialog} className="record-dialog" aria-labelledby="knowledge-title" onCancel={(event) => { event.preventDefault(); if (!saving) onClose(); }}>
    <div className="dialog-header"><div><h2 id="knowledge-title">دانش محصول: {productName}</h2><p>به سؤال‌های مربوط به محصول پاسخ دهید. پیشنهادهای سیستم تا زمان تأیید شما قطعی نیستند.</p></div><button type="button" className="icon-button" onClick={onClose} disabled={!!saving} aria-label="بستن"><X size={20}/></button></div>
    <div style={{ padding: "16px 24px" }}><label className="form-field">روش سؤال‌ها<select value={questionMode} disabled={!!saving} onChange={(event) => setQuestionMode(event.target.value as "default" | "ai")}><option value="default">سؤال‌های پیش‌فرض</option><option value="ai">سؤال‌های هوش مصنوعی</option></select></label><button type="button" className="button button-secondary knowledge-action knowledge-restart" disabled={loading || !!saving || !shownFields.length} onClick={startFromFirstQuestion}>شروع از سؤال اول</button></div>
    {canEdit && <div style={{ padding: "0 24px 16px" }}><p>برای تولید سؤال، نام و توضیحات محصول و حداکثر ۲۰ پاسخ تأییدشده به سرویس انتخابی ارسال می‌شوند. برای تحلیل پاسخ، نام و توضیحات ارسال می‌شوند. سرویس ابری ممکن است هزینه داشته باشد؛ سرویس شبکه محلی نیز این اطلاعات را دریافت می‌کند.</p><label><input type="checkbox" checked={allowAnalysis} disabled={!!saving} onChange={(event) => setAllowAnalysis(event.target.checked)}/> ارسال اطلاعات به سرویس انتخابی و هزینه احتمالی را می‌پذیرم.</label> <button type="button" className="button button-generate" disabled={!allowAnalysis || !!saving || loading} onClick={() => void generateQuestions()}>{saving === "questions" ? "در حال تولید سؤال..." : "تولید سؤال با هوش مصنوعی"}</button> <button type="button" className="button button-secondary" disabled={!allowAnalysis || !!saving || loading} onClick={() => void analyze()}>{saving === "analysis" ? "در حال تحلیل..." : "تحلیل توضیحات محصول"}</button></div>}
    {error && <p className="form-error" role="alert">{error} <button type="button" className="button button-secondary" disabled={!!saving} onClick={() => void load()}>دریافت مجدد</button></p>}
    {message && <p className="form-error" role="status">{message}</p>}
    {loading ? <div className="empty-state">در حال دریافت اطلاعات...</div> : !error && shownFields.length === 0 ? <div className="empty-state">{questionMode === "ai" ? "هنوز سؤال هوش مصنوعی تولید نشده است." : "سؤالی برای این محصول موجود نیست."}</div> : <div className="dialog-fields" style={{ gridTemplateColumns: "1fr" }}>{shownFields.map((field) => <form key={field.key} className="form-field" onSubmit={(event) => { event.preventDefault(); void save(field); }}>
      <label htmlFor={`knowledge-${field.key}`}><strong>{field.label}</strong> — {field.question}</label>
      <small>وضعیت: {statuses[field.status] ?? field.status} · منبع: {field.source ? sources[field.source] ?? field.source : "نامشخص"}</small>
      <input id={`knowledge-${field.key}`} value={answers[field.key] ?? ""} onChange={(event) => { const value = event.target.value; if (!conflicts[field.key] && value.trim() === (field.value ?? "")) delete draftRevisions.current[field.key]; else if (!(field.key in draftRevisions.current)) draftRevisions.current[field.key] = field.revision; setAnswers((current) => ({ ...current, [field.key]: value })); }} disabled={!canEdit || !!saving} maxLength={4000} />
      {conflicts[field.key] && <div role="alert"><p>پاسخ فعلی سرور: {field.value || "ثبت نشده"}</p><button type="button" className="button button-secondary" disabled={!!saving} onClick={() => { draftRevisions.current[field.key] = field.revision; setConflicts((current) => { const next = { ...current }; delete next[field.key]; return next; }); setError(""); }}>حفظ پیش‌نویس و ویرایش بر اساس نسخه فعلی</button> <button type="button" className="button button-secondary" disabled={!!saving} onClick={() => { delete draftRevisions.current[field.key]; setAnswers((current) => ({ ...current, [field.key]: field.value ?? "" })); setConflicts((current) => { const next = { ...current }; delete next[field.key]; return next; }); setError(""); }}>استفاده از پاسخ سرور</button></div>}
      {field.status === "Confirmed" && (answers[field.key] ?? "").trim() !== (field.value ?? "") && <small>تغییرات هنوز ثبت و تأیید نشده‌اند.</small>}
      {canEdit && <div className="knowledge-actions"><button type="submit" className={`button knowledge-action ${field.status === "Confirmed" && (answers[field.key] ?? "").trim() === (field.value ?? "") ? "button-confirmed" : "button-secondary"}`} disabled={!!saving || !!conflicts[field.key]}>{saving === field.key ? "در حال ثبت..." : field.status === "Confirmed" ? "ویرایش و تأیید پاسخ" : "ثبت و تأیید پاسخ"}</button>
      {field.key.startsWith("ai_") && <button type="button" className="button button-danger knowledge-action" disabled={!!saving} onClick={() => void deleteQuestion(field)}>حذف سؤال</button>}</div>}
    </form>)}</div>}
    <div className="dialog-actions"><button type="button" className="button button-secondary" disabled={!!saving} onClick={onClose}>بستن</button></div>
  </dialog>;
}
