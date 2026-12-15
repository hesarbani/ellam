"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type Entity = { id: string; entityType: string; sourceEntityKey: string; sourceUrl: string; lastObservedAt: string };
type Field = { id: string; fieldName: string; rawValue: string; normalizedValue: string | null; evidence: string; method: string; confidence: number | null; reviewStatus: string; revision: number };
type Page<T> = { items: T[]; totalCount: number; page: number; pageSize: number };

export function SourceExtractedEntitiesDialog({ source, onClose }: { source: { id: string; name: string }; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [page, setPage] = useState(1);
  const [input, setInput] = useState("");
  const [type, setType] = useState("");
  const [entities, setEntities] = useState<Page<Entity> | null>(null);
  const [selected, setSelected] = useState<Entity | null>(null);
  const [fieldPage, setFieldPage] = useState(1);
  const [fields, setFields] = useState<Page<Field> | null>(null);
  const [loading, setLoading] = useState(true);
  const [fieldsLoading, setFieldsLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [reviewMessage, setReviewMessage] = useState("");
  const base = `/api/v1/sources/${source.id}/extracted-entities`;

  useEffect(() => { const node = dialog.current; node?.showModal(); return () => node?.close(); }, []);
  const loadEntities = useCallback(async (signal?: AbortSignal) => {
    try {
      const params = new URLSearchParams({ page: String(page), pageSize: "10" });
      if (type) params.set("type", type);
      const response = await apiFetch(`${base}?${params}`, { signal });
      if (!response.ok) throw new Error(response.status === 403 ? "فقط مالک یا مدیر به این بخش دسترسی دارد." : response.status === 401 ? "نشست شما منقضی شده است." : "دریافت موجودیت‌ها ممکن نشد.");
      const data: Page<Entity> = await response.json();
      if (!signal?.aborted) { setEntities(data); setError(""); }
    } catch (reason) { if (!signal?.aborted) setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { if (!signal?.aborted) setLoading(false); }
  }, [base, page, type]);
  const loadFields = useCallback(async (signal?: AbortSignal) => {
    if (!selected) return;
    try {
      const response = await apiFetch(`${base}/${selected.id}/fields?page=${fieldPage}&pageSize=10`, { signal });
      if (!response.ok) throw new Error(response.status === 403 ? "دسترسی به ویژگی‌ها مجاز نیست." : "دریافت ویژگی‌ها ممکن نشد.");
      const data: Page<Field> = await response.json();
      if (!signal?.aborted) { setFields(data); setError(""); }
    } catch (reason) { if (!signal?.aborted) setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { if (!signal?.aborted) setFieldsLoading(false); }
  }, [base, fieldPage, selected]);
  useEffect(() => { const controller = new AbortController(); const timer = window.setTimeout(() => void loadEntities(controller.signal), 0); return () => { window.clearTimeout(timer); controller.abort(); }; }, [loadEntities]);
  useEffect(() => { const controller = new AbortController(); const timer = window.setTimeout(() => void loadFields(controller.signal), 0); return () => { window.clearTimeout(timer); controller.abort(); }; }, [loadFields]);

  async function review(field: Field, decision: "Approved" | "Rejected") {
    if (!selected || busy) return;
    setBusy(true); setError(""); setReviewMessage("");
    try {
      const response = await apiFetch(`${base}/${selected.id}/fields/${field.id}/review`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ decision, revision: field.revision }) });
      if (response.status === 409) { await loadFields(); setError("این ویژگی هم‌زمان تغییر کرده است؛ اطلاعات تازه را بررسی و دوباره اقدام کنید."); return; }
      if (!response.ok) throw new Error(response.status === 403 ? "نقش شما مجوز بررسی ندارد." : response.status === 401 ? "نشست شما منقضی شده است." : "ثبت بررسی انجام نشد.");
      await loadFields(); setReviewMessage("نتیجه بررسی ثبت شد.");
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }

  return <dialog ref={dialog} className="record-dialog" aria-labelledby="entities-title" onCancel={(event) => { event.preventDefault(); if (!busy) onClose(); }}>
    <div className="dialog-header"><div><h2 id="entities-title">داده‌های عمومی {source.name}</h2><p>مرور و بررسی ویژگی‌های ثبت‌شده</p></div><button type="button" className="icon-button" onClick={onClose} disabled={busy} aria-label="بستن"><X size={20}/></button></div>
    <div className="notice">در حال حاضر داده‌های این بخش از طریق ثبت دستی یا API وارد می‌شوند و برای بررسی نگهداری می‌شوند؛ استخراج خودکار و انتقال به بانک مشتریان به این بخش متصل نشده‌اند.</div>
    <form className="row-actions" onSubmit={(event) => { event.preventDefault(); const value = input.trim(); if (page !== 1 || value !== type) { setLoading(true); setPage(1); setType(value); setSelected(null); setFields(null); } }}><label className="form-field">جست‌وجوی نوع دقیق موجودیت<input value={input} maxLength={64} onChange={(event) => setInput(event.target.value)}/></label><button type="submit" className="button">جست‌وجو</button></form>
    {error && <p className="form-error" role="alert">{error}</p>}{reviewMessage && <p role="status">{reviewMessage}</p>}
    <div className="table-wrap"><table><thead><tr><th>نوع</th><th>شناسه در منبع</th><th>نشانی منبع</th><th>آخرین مشاهده</th><th>عملیات</th></tr></thead><tbody>{entities?.items.map((item) => <tr key={item.id}><td>{item.entityType}</td><td>{item.sourceEntityKey}</td><td dir="ltr">{item.sourceUrl}</td><td>{new Date(item.lastObservedAt).toLocaleString("fa-IR")}</td><td><button className="button" type="button" onClick={() => { if (selected?.id === item.id) return; setSelected(item); setFields(null); setFieldsLoading(true); setFieldPage(1); setReviewMessage(""); }}>مشاهده ویژگی‌ها</button></td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !entities?.items.length ? <div className="empty-state">موجودیتی ثبت نشده است.</div> : null}</div>
    {entities && <Pagination page={entities.page} pageSize={entities.pageSize} total={entities.totalCount} onPageChange={(next) => { setLoading(true); setPage(next); }}/>}
    {selected && <section><h3>ویژگی‌های {selected.sourceEntityKey}</h3><div className="table-wrap"><table><thead><tr><th>ویژگی</th><th>مقدار خام</th><th>مقدار پالایش‌شده</th><th>شاهد</th><th>روش و اطمینان</th><th>وضعیت</th><th>بررسی</th></tr></thead><tbody>{fields?.items.map((field) => <tr key={field.id}><td>{field.fieldName}</td><td>{field.rawValue}</td><td>{field.normalizedValue ?? "—"}</td><td>{field.evidence}</td><td>{field.method} / {field.confidence ?? "—"}</td><td>{field.reviewStatus === "Approved" ? "تأییدشده" : field.reviewStatus === "Rejected" ? "ردشده" : "در انتظار بررسی"}</td><td><div className="row-actions"><button type="button" className="button" disabled={busy || field.reviewStatus === "Approved"} onClick={() => void review(field, "Approved")}>تأیید</button><button type="button" className="button" disabled={busy || field.reviewStatus === "Rejected"} onClick={() => void review(field, "Rejected")}>رد</button></div></td></tr>)}</tbody></table>{fieldsLoading ? <div className="empty-state">در حال دریافت...</div> : !error && !fields?.items.length ? <div className="empty-state">ویژگی‌ای ثبت نشده است.</div> : null}</div>{fields && <Pagination page={fields.page} pageSize={fields.pageSize} total={fields.totalCount} onPageChange={(next) => { setFieldsLoading(true); setFieldPage(next); }}/>}</section>}
    <div className="dialog-actions"><button type="button" className="button button-secondary" onClick={onClose} disabled={busy}>بستن</button></div>
  </dialog>;
}
