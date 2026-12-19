"use client";
import { useEffect, useRef, useState } from "react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type Review = { id: string; title: string; url: string; reason: string; phones: string[] };
type Candidate = { id: string; name: string; phone: string };
type Page<T> = { items: T[]; total: number };
const reasons: Record<string, string> = { AMBIGUOUS_EVIDENCE: "هویت آگهی‌دهنده نامشخص است", SHARED_PHONE: "شماره در رکورد دیگری وجود دارد", CONFLICTING_EVIDENCE: "شواهد متناقض هستند", SOURCE_UNAVAILABLE: "منبع در دسترس یا تأییدشده نیست", PHONE_UNAVAILABLE: "شماره تأییدشده وجود ندارد", INVALID_NAME: "نام معتبر نیست", EXISTING_SOURCE_URL: "نشانی منبع قبلاً ثبت شده است" };

export function AdvertisementReviewDialog({ selected, onClose, onResolved }: {
  selected: Review; onClose: () => void; onResolved: () => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [error, setError] = useState("");
  const [kind, setKind] = useState<"Person" | "Business">("Person");
  const [query, setQuery] = useState(""); const [candidatePage, setCandidatePage] = useState(1); const [candidates, setCandidates] = useState<Candidate[]>([]);
  const [candidateTotal, setCandidateTotal] = useState(0); const [candidateError, setCandidateError] = useState(""); const [candidateLoading, setCandidateLoading] = useState(false); const [busy, setBusy] = useState(false);
  useEffect(() => {
    const element = dialog.current;
    element?.showModal();
    return () => element?.close();
  }, []);
  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => { setCandidateLoading(true); setCandidateError(""); try {
      const params = new URLSearchParams({ kind, search: query.trim(), page: String(candidatePage) });
      const response = await apiFetch(`/api/v1/advertisement-party-reviews/candidates?${params}`, { signal: controller.signal });
      if (!response.ok) throw new Error(); const data: Page<Candidate> = await response.json();
      if (!controller.signal.aborted) { setCandidates(data.items); setCandidateTotal(data.total); }
    } catch { if (!controller.signal.aborted) setCandidateError("دریافت گزینه‌ها ممکن نشد."); }
    finally { if (!controller.signal.aborted) setCandidateLoading(false); } }, 250);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [kind, query, candidatePage]);
  async function resolve(action: "Dismiss" | "Person" | "Business", partyId?: string) {
    if (busy) return;
    const prompt = action === "Dismiss" ? "بررسی بسته شود؟ پیوند قبلی، در صورت وجود، بدون تغییر باقی می‌ماند." : "تأیید می‌کنید آگهی واقعاً متعلق به رکورد انتخاب‌شده است؟ شماره مشترک به تنهایی اثبات هویت نیست.";
    if (!window.confirm(prompt)) return;
    setBusy(true); setError("");
    try { const response = await apiFetch(`/api/v1/advertisement-party-reviews/${selected.id}/resolve`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ action, partyId: partyId ?? null, confirmed: true }) });
      if (!response.ok) { const result = await response.json().catch(() => null); throw new Error(result?.error || "ثبت تصمیم انجام نشد."); }
      onResolved();
    } catch (reason) { setError(reason instanceof Error ? reason.message : "ثبت تصمیم انجام نشد."); }
    finally { setBusy(false); }
  }
  return <dialog ref={dialog} className="record-dialog" aria-labelledby="review-title" onCancel={event => { event.preventDefault(); if (!busy) onClose(); }}>
    <div className="dialog-header"><h2 id="review-title">بررسی آگهی «{selected.title}»</h2><button type="button" aria-label="بستن" disabled={busy} onClick={onClose}>×</button></div>
    <div className="p-4 space-y-3">
      {error && <p className="form-error" role="alert">{error}</p>}
      <p dir="ltr">{selected.phones.join("، ") || "—"}</p>
      <p>{reasons[selected.reason] ?? selected.reason}</p>
      {/^https:\/\//.test(selected.url) && <p><a href={selected.url} target="_blank" rel="noopener noreferrer">مشاهده آگهی در منبع</a></p>}
      <p>شمارهٔ مشترک به‌تنهایی اثبات هویت نیست. رکورد موجود را فقط پس از تطبیق هویت انتخاب کنید. اگر رکورد وجود ندارد، ابتدا آن را در مخاطبان یا کسب‌وکارها ایجاد کنید.</p>
      <div className="grid grid-cols-1 gap-4 md:grid-cols-2"><label className="form-field">نوع رکورد<select value={kind} onChange={event => { setKind(event.target.value as "Person" | "Business"); setCandidatePage(1); setCandidates([]); }}><option value="Person">مخاطب</option><option value="Business">کسب‌وکار</option></select></label><label className="form-field">جستجو در نام یا شماره<input maxLength={150} value={query} onChange={event => { setCandidates([]); setQuery(event.target.value); setCandidatePage(1); }}/></label></div>
      {candidateError && <p className="form-error" role="alert">{candidateError}</p>}
      <div className="table-wrap"><table><thead><tr><th>نام</th><th>شماره</th><th>عملیات</th></tr></thead><tbody>{!candidateLoading && candidates.map(candidate => <tr key={candidate.id}><td>{candidate.name || "نامشخص"}</td><td dir="ltr">{candidate.phone || "—"}</td><td><button className="button button-secondary" type="button" disabled={busy} onClick={() => void resolve(kind, candidate.id)}>انتخاب و اتصال</button></td></tr>)}</tbody></table>{candidateLoading ? <div className="empty-state">در حال دریافت...</div> : !candidateError && !candidates.length ? <div className="empty-state">رکوردی پیدا نشد.</div> : null}</div>
      {!candidateLoading && !candidateError && <Pagination page={candidatePage} pageSize={10} total={candidateTotal} onPageChange={next => { setCandidates([]); setCandidatePage(next); }}/>}
      <div className="dialog-actions"><button className="button button-secondary" type="button" disabled={busy} onClick={() => void resolve("Dismiss")}>بستن بررسی بدون تغییر پیوند</button><button className="button" type="button" disabled={busy} onClick={onClose}>انصراف</button></div>
    </div>
  </dialog>;
}
