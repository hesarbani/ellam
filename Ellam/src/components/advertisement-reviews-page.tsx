"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type Review = { id: string; title: string; url: string; sourceName: string; reason: string; updatedAt: string; phones: string[] };
type Candidate = { id: string; name: string; phone: string };
type Page<T> = { items: T[]; total: number };
const reasons: Record<string, string> = { AMBIGUOUS_EVIDENCE: "هویت آگهی‌دهنده نامشخص است", SHARED_PHONE: "شماره در رکورد دیگری وجود دارد", CONFLICTING_EVIDENCE: "شواهد متناقض هستند", SOURCE_UNAVAILABLE: "منبع در دسترس یا تأییدشده نیست", PHONE_UNAVAILABLE: "شماره تأییدشده وجود ندارد", INVALID_NAME: "نام معتبر نیست", EXISTING_SOURCE_URL: "نشانی منبع قبلاً ثبت شده است" };

export function AdvertisementReviewsPage() {
  const [items, setItems] = useState<Review[]>([]); const [total, setTotal] = useState(0); const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true); const [error, setError] = useState(""); const [revision, setRevision] = useState(0);
  const [selected, setSelected] = useState<Review | null>(null); const [kind, setKind] = useState<"Person" | "Business">("Person");
  const [query, setQuery] = useState(""); const [candidatePage, setCandidatePage] = useState(1); const [candidates, setCandidates] = useState<Candidate[]>([]);
  const [candidateTotal, setCandidateTotal] = useState(0); const [candidateError, setCandidateError] = useState(""); const [candidateLoading, setCandidateLoading] = useState(false); const [busy, setBusy] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => { setLoading(true); setError(""); try {
      const response = await apiFetch(`/api/v1/advertisement-party-reviews?status=Pending&page=${page}&pageSize=20`, { signal: controller.signal });
      if (!response.ok) throw new Error(response.status === 403 ? "برای بررسی آگهی‌ها نقش مدیر یا مالک لازم است." : "دریافت موارد بررسی ممکن نشد.");
      const data: Page<Review> = await response.json(); if (controller.signal.aborted) return;
      const last = Math.max(1, Math.ceil(data.total / 20)); if (page > last) { setPage(last); return; }
      setItems(data.items); setTotal(data.total);
    } catch (reason) { if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : "دریافت موارد بررسی ممکن نشد."); }
    finally { if (!controller.signal.aborted) setLoading(false); } }, 0);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [page, revision]);
  useEffect(() => {
    if (!selected) return;
    const controller = new AbortController();
    const timer = window.setTimeout(async () => { setCandidateLoading(true); setCandidateError(""); try {
      const params = new URLSearchParams({ kind, search: query.trim(), page: String(candidatePage) });
      const response = await apiFetch(`/api/v1/advertisement-party-reviews/candidates?${params}`, { signal: controller.signal });
      if (!response.ok) throw new Error(); const data: Page<Candidate> = await response.json();
      if (!controller.signal.aborted) { setCandidates(data.items); setCandidateTotal(data.total); }
    } catch { if (!controller.signal.aborted) setCandidateError("دریافت گزینه‌ها ممکن نشد."); }
    finally { if (!controller.signal.aborted) setCandidateLoading(false); } }, 250);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [selected, kind, query, candidatePage]);
  async function resolve(action: "Dismiss" | "Person" | "Business", partyId?: string) {
    if (!selected || busy) return;
    const prompt = action === "Dismiss" ? "بررسی بسته شود؟ پیوند قبلی، در صورت وجود، بدون تغییر باقی می‌ماند." : "تأیید می‌کنید آگهی واقعاً متعلق به رکورد انتخاب‌شده است؟ شماره مشترک به تنهایی اثبات هویت نیست.";
    if (!window.confirm(prompt)) return;
    setBusy(true); setError("");
    try { const response = await apiFetch(`/api/v1/advertisement-party-reviews/${selected.id}/resolve`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ action, partyId: partyId ?? null, confirmed: true }) });
      if (!response.ok) { const result = await response.json().catch(() => null); throw new Error(result?.error || "ثبت تصمیم انجام نشد."); }
      setSelected(null); setRevision(value => value + 1);
    } catch (reason) { setError(reason instanceof Error ? reason.message : "ثبت تصمیم انجام نشد."); }
    finally { setBusy(false); }
  }
  return <main className="page-content"><div className="breadcrumbs"><Link href="/">پیشخوان</Link> / بانک اطلاعاتی / بررسی آگهی‌ها</div>
    <div className="page-heading"><div><div className="eyebrow"><span/> بانک اطلاعاتی</div><h1>بررسی آگهی‌ها</h1><p>تعیین تکلیف مواردی که هویت آگهی‌دهنده به‌طور قطعی مشخص نشده است.</p></div></div>
    <div className="notice"><div><strong>بررسی انسانی</strong><p>شماره مشترک به‌تنهایی اثبات هویت نیست. پیش از اتصال، آگهی و رکورد را بررسی کنید. اتصال یا ثبت شماره مجوز تماس نیست.</p></div></div>
    {error && <p className="form-error" role="alert">{error}</p>}
    <section className="panel table-panel"><div className="panel-header"><h2>موارد در انتظار بررسی</h2><span>{total.toLocaleString("fa-IR")} مورد</span></div>
      <div className="table-wrap"><table><thead><tr><th>آگهی</th><th>منبع</th><th>دلیل بررسی</th><th>شماره</th><th>زمان</th><th>عملیات</th></tr></thead><tbody>
        {!loading && !error && items.map(item => <tr key={item.id}><td>{item.title}</td><td>{item.sourceName}</td><td>{reasons[item.reason] ?? item.reason}</td><td dir="ltr">{item.phones.join("، ") || "—"}</td><td>{new Date(item.updatedAt).toLocaleString("fa-IR")}</td><td><button className="button button-secondary" type="button" onClick={() => { setSelected(item); setCandidatePage(1); setQuery(""); }}>بررسی</button></td></tr>)}
      </tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !items.length ? <div className="empty-state">موردی در انتظار بررسی نیست.</div> : null}</div>
      {!loading && !error && <Pagination page={page} pageSize={20} total={total} onPageChange={setPage}/>}
    </section>
    {selected && <section className="panel p-4" aria-label="تعیین تکلیف آگهی"><h2>تعیین تکلیف: {selected.title}</h2><p>{reasons[selected.reason] ?? selected.reason}</p>
      {/^https:\/\//.test(selected.url) && <p><a href={selected.url} target="_blank" rel="noopener noreferrer">مشاهده آگهی در منبع</a></p>}
      <p>رکورد موجود را فقط پس از تطبیق هویت انتخاب کنید. اگر رکورد وجود ندارد، ابتدا آن را در مخاطبان یا کسب‌وکارها ایجاد کنید.</p>
      <div className="grid grid-cols-1 gap-4 md:grid-cols-2"><label className="form-field">نوع رکورد<select value={kind} onChange={event => { setKind(event.target.value as "Person" | "Business"); setCandidatePage(1); setCandidates([]); }}><option value="Person">مخاطب</option><option value="Business">کسب‌وکار</option></select></label><label className="form-field">جستجو در نام یا شماره<input maxLength={150} value={query} onChange={event => { setQuery(event.target.value); setCandidatePage(1); }}/></label></div>
      {candidateError && <p className="form-error" role="alert">{candidateError}</p>}
      <div className="table-wrap"><table><thead><tr><th>نام</th><th>شماره</th><th>عملیات</th></tr></thead><tbody>{!candidateLoading && candidates.map(candidate => <tr key={candidate.id}><td>{candidate.name || "نامشخص"}</td><td dir="ltr">{candidate.phone || "—"}</td><td><button className="button button-secondary" type="button" disabled={busy} onClick={() => void resolve(kind, candidate.id)}>انتخاب و اتصال</button></td></tr>)}</tbody></table>{candidateLoading ? <div className="empty-state">در حال دریافت...</div> : !candidateError && !candidates.length ? <div className="empty-state">رکوردی پیدا نشد.</div> : null}</div>
      {!candidateLoading && !candidateError && <Pagination page={candidatePage} pageSize={10} total={candidateTotal} onPageChange={setCandidatePage}/>}
      <div className="dialog-actions"><button className="button button-secondary" type="button" disabled={busy} onClick={() => void resolve("Dismiss")}>بستن بررسی بدون تغییر پیوند</button><button className="button" type="button" disabled={busy} onClick={() => setSelected(null)}>انصراف</button></div>
    </section>}
  </main>;
}
