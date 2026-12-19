"use client";

import Link from "next/link";
import { useCallback, useEffect, useState } from "react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";
import { crawlerErrorDescription } from "@/lib/crawler-errors";

type Policy = { enabled: boolean; provider: string; model: string; externalTransferAuthorized: boolean; revision: number };
type Proposal = { id: string; sourceUrl: string; sourceRevision: number; profileId: string; provider: string; model: string; evidenceJson: string; createdAt: string; pageType?: string | null; isActive?: boolean | null; activationCode?: string | null; validationCode?: string | null; validationConfirmedCount?: number | null; validationSampleCount?: number | null };
type ProposalPage = { items: Proposal[]; totalCount: number; page: number; pageSize: number };
type StructureJob = { id: string; status: string; attempts: number; lastErrorCode: string | null; createdAt: string; completedAt: string | null };
type JobPage = { items: StructureJob[]; totalCount: number; page: number; pageSize: number };
const fieldLabels: Record<string, string> = {
  name: "نام", phone: "تلفن", email: "ایمیل", website: "وب‌سایت", address: "نشانی",
  city: "شهر", description: "شرح", category: "دسته", latitude: "عرض جغرافیایی",
  longitude: "طول جغرافیایی", imageUrl: "تصویر", detail_link: "پیوند جزئیات", category_link: "پیوند دسته",
};

function ruleRows(rulesJson: string, evidenceJson: string) {
  try {
    const fields = JSON.parse(rulesJson).fields;
    const witnesses = JSON.parse(evidenceJson);
    if (!Array.isArray(fields) || !Array.isArray(witnesses)) return [];
    return fields.map(({ name, method, selector }) => {
      if ([name, method, selector].some(value => typeof value !== "string")) throw Error();
      const evidence = witnesses.find(item => (item?.Name ?? item?.name) === name);
      const quote = evidence?.Evidence ?? evidence?.evidence;
      return { name, method, selector, quote: typeof quote === "string" ? quote : "—" };
    });
  } catch { return []; }
}

function RuleEvidence({ rulesJson, evidenceJson }: { rulesJson: string; evidenceJson: string }) {
  const rows = ruleRows(rulesJson, evidenceJson);
  return <>
    <h4>قواعد پیشنهادی و شواهد هر فیلد</h4>
    {rows.length ? <div className="table-wrap">
      <table><thead><tr><th>فیلد</th><th>روش</th><th>انتخابگر</th><th>شاهد ساختاری</th></tr></thead>
        <tbody>{rows.map(({ name, method, selector, quote }, index) => <tr key={index}>
          <td>{Object.hasOwn(fieldLabels, name) ? fieldLabels[name] : name}</td><td dir="ltr">{method}</td>
          <td dir="ltr"><code>{selector}</code></td>
          <td dir="auto" style={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere", maxWidth: 450 }}>{quote}</td>
        </tr>)}</tbody>
      </table>
    </div> : <p role="status">برای بررسی این نسخه، جزئیات فنی را باز کنید.</p>}
    <details><summary>جزئیات فنی</summary>
      <pre dir="ltr" style={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{rulesJson}</pre>
      <pre dir="ltr" style={{ whiteSpace: "pre-wrap", overflowWrap: "anywhere" }}>{evidenceJson}</pre>
    </details>
  </>;
}
const jobStatuses: Record<string, string> = { Pending: "در انتظار", Leased: "در حال اجرا", Completed: "تکمیل‌شده", DeadLetter: "خطای نهایی", NeedsReview: "نیازمند بررسی", Paused: "متوقف", Cancelled: "لغوشده" };
const validationReasons: Record<string, string> = {
  VALIDATED: "قواعد در ارزیابی معتبر شناخته شدند.",
  UNSUPPORTED_FIELDS: "برخی فیلدهای پیشنهادی برای اعتبارسنجی پشتیبانی نمی‌شوند.",
  INSUFFICIENT_SAMPLES: "تعداد نمونه‌های مستقل برای ارزیابی کافی نبود.",
  NO_SCOPED_SAMPLES: "نمونه مستقلی در محدوده قواعد پیدا نشد.",
  FALSE_POSITIVE: "قواعد روی صفحه نامرتبط نیز اطلاعات استخراج کردند.",
  NAME_MISMATCH: "نام استخراج‌شده با شواهد صفحه مطابقت نداشت.",
  CONTACT_MISMATCH: "اطلاعات تماس استخراج‌شده با شواهد صفحه مطابقت نداشت.",
  INSUFFICIENT_CONFIRMED: "تعداد نتایج تأییدشده برای فعال‌سازی کافی نبود.",
  PAGE_TYPE_REQUIRES_REVIEW: "نوع صفحه هنوز مستقل تأیید نشده است؛ پیشنهاد خودکار فعال نمی‌شود.",
  PAGE_TYPE_UNVERIFIABLE: "شواهد مستقل برای تشخیص نوع صفحه کافی نبود.",
  VALIDATION_DESTINATION_LIMIT: "تعداد مقصدهای فهرست برای بررسی مستقل از حد مجاز بیشتر است؛ پیشنهاد تا بررسی بیشتر غیرفعال می‌ماند.",
  PAGE_TYPE_MISMATCH: "نوع صفحه با شواهد مستقل مطابقت نداشت.",
  FIELD_MISMATCH: "اطلاعات استخراج‌شده با شواهد مستقل مطابقت نداشت.",
  FIELD_UNVERIFIABLE: "شاهد مستقلی برای تأیید اطلاعات استخراج‌شده پیدا نشد.",
};
const activationReasons: Record<string, string> = {
  ACTIVE: "این نسخه فعال است.",
  ACTIVE_PROFILE_EXISTS: "نسخه فعال دیگری وجود دارد؛ این پیشنهاد به‌صورت خودکار فعال نشده است.",
  AWAITING_REVIEW: "این پیشنهاد فعال نشده است؛ نتیجه اعتبارسنجی را بررسی کنید.",
  STALE_SOURCE_REVISION: "نسخه منبع پس از ایجاد پیشنهاد تغییر کرده است.",
};
const pageTypes: Record<string, string> = { BusinessDetail: "جزئیات کسب‌وکار", Listing: "فهرست", Category: "دسته‌بندی", Unknown: "شناسایی اولیه", Legacy: "تحلیل قدیمی" };

function proposalStatus(item: Proposal) {
  if (typeof item.isActive !== "boolean") return "وضعیت فعال‌سازی در دسترس نیست";
  return item.isActive ? "فعال" : "غیرفعال";
}

function validationReason(item: Proposal) {
  if (!item.validationCode) return "دلیل اعتبارسنجی برای این پیشنهاد ثبت نشده است.";
  return validationReasons[item.validationCode] ?? `کد اعتبارسنجی: ${item.validationCode}`;
}

function activationReason(item: Proposal) {
  if (!item.activationCode) return "دلیل وضعیت فعال‌سازی برای این پیشنهاد ثبت نشده است.";
  if (item.activationCode === "AWAITING_REVIEW" && item.validationCode && item.validationCode !== "VALIDATED")
    return "پیشنهاد به دلیل نتیجه اعتبارسنجی فعال نشده است.";
  return activationReasons[item.activationCode] ?? `کد فعال‌سازی: ${item.activationCode}`;
}

export function SourceStructureAi({ sourceId, active }: { sourceId: string; active: boolean }) {
  const [policy, setPolicy] = useState<Policy | null>(null);
  const [page, setPage] = useState(1);
  const [proposals, setProposals] = useState<ProposalPage | null>(null);
  const [jobPage, setJobPage] = useState(1);
  const [jobs, setJobs] = useState<JobPage | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [loadError, setLoadError] = useState("");
  const [message, setMessage] = useState("");
  const [refreshError, setRefreshError] = useState("");
  const [lastRefresh, setLastRefresh] = useState<Date | null>(null);
  const [viewed, setViewed] = useState<{ rulesJson: string; evidenceJson: string } | null>(null);
  const base = `/api/v1/sources/${encodeURIComponent(sourceId)}`;

  const loadPolicy = useCallback(async (signal?: AbortSignal) => {
    const response = await apiFetch(`${base}/structure-ai-policy`, { signal });
    if (!response.ok) throw new Error(response.status === 403 ? "فقط مالک یا مدیر به تنظیمات تحلیل ساختار دسترسی دارد." : "دریافت وضعیت تحلیل ساختار ممکن نشد.");
    const result: Policy = await response.json();
    if (!signal?.aborted) setPolicy(result);
  }, [base]);
  const loadProposals = useCallback(async (signal?: AbortSignal) => {
    const response = await apiFetch(`${base}/structure-ai-proposals?page=${page}&pageSize=10`, { signal });
    if (!response.ok) throw new Error(response.status === 403 ? "فقط مالک یا مدیر به پیشنهادها دسترسی دارد." : "دریافت پیشنهادهای تحلیل ساختار ممکن نشد.");
    const result: ProposalPage = await response.json();
    if (!signal?.aborted) setProposals(result);
  }, [base, page]);
  const loadJobs = useCallback(async (signal?: AbortSignal) => {
    const response = await apiFetch(`${base}/structure-ai-jobs?page=${jobPage}&pageSize=10`, { signal });
    if (!response.ok) throw new Error("دریافت وضعیت اجراهای تحلیل ساختار ممکن نشد.");
    const result: JobPage = await response.json();
    if (!signal?.aborted) setJobs(result);
  }, [base, jobPage]);
  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(() => { void Promise.all([loadPolicy(controller.signal), loadProposals(controller.signal), loadJobs(controller.signal)]).then(() => { if (!controller.signal.aborted) setLoadError(""); }).catch((reason) => { if (!controller.signal.aborted) setLoadError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }); }, 0);
    return () => { window.clearTimeout(timer); controller.abort(); };
  }, [loadPolicy, loadProposals, loadJobs]);

  useEffect(() => {
    if (!active || busy) return;
    const controller = new AbortController();
    let timer: number;
    const refresh = async () => {
      if (document.visibilityState === "visible") {
        try {
          await Promise.all([loadPolicy(controller.signal), loadJobs(controller.signal), loadProposals(controller.signal)]);
          if (!controller.signal.aborted) { setLoadError(""); setRefreshError(""); setLastRefresh(new Date()); }
        } catch {
          if (!controller.signal.aborted) setRefreshError("به‌روزرسانی خودکار ناموفق بود؛ اطلاعات نمایش‌داده‌شده ممکن است قدیمی باشند. اتصال یا نشست خود را بررسی کنید.");
        }
      }
      if (!controller.signal.aborted) timer = window.setTimeout(() => void refresh(), 15000);
    };
    timer = window.setTimeout(() => void refresh(), 15000);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [active, busy, loadPolicy, loadJobs, loadProposals]);

  async function save(enabled: boolean) {
    if (!policy || busy) return;
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(`${base}/structure-ai-policy`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled, allowExternalTransfer: false, revision: policy.revision }) });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        if (response.status === 409) await loadPolicy();
        throw new Error(body?.error || body?.detail || "ذخیره تنظیم تحلیل ساختار ممکن نشد.");
      }
      const result: Policy = await response.json();
      setPolicy(result); setMessage(result.enabled ? "تحلیل ساختار سایت فعال شد." : "تحلیل ساختار سایت غیرفعال شد.");
      await loadJobs();
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }
  async function view(item: Proposal) {
    if (busy) return;
    setBusy(true); setError("");
    try {
      const response = await apiFetch(`${base}/website-profiles/${encodeURIComponent(item.profileId)}`);
      if (!response.ok) throw new Error("دریافت قواعد پیشنهادی ممکن نشد.");
      const data: { rulesJson: string } = await response.json();
      setViewed({ rulesJson: data.rulesJson, evidenceJson: item.evidenceJson });
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }
  async function retry(id: string) {
    if (busy) return;
    setBusy(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(`${base}/structure-ai-jobs/${encodeURIComponent(id)}/retry`, { method: "POST" });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        throw new Error(body?.error || "ثبت تلاش مجدد ممکن نشد؛ وضعیت منبع و تنظیمات را بررسی کنید.");
      }
      setMessage("تحلیل برای تلاش مجدد در صف قرار گرفت.");
      await loadJobs();
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }
  return <section aria-labelledby="structure-ai-title">
    <h3 id="structure-ai-title">تحلیل خودکار ساختار سایت</h3>
    <p>این تنظیم مستقل از تحلیل اطلاعات کسب‌وکار است. ساختار نمونه‌هایی از صفحات بررسی و قواعد پیشنهادی با صفحات مستقل ارزیابی می‌شوند. فعال بودن تنظیم تحلیل به معنی فعال بودن پیشنهادها نیست؛ وضعیت و نتیجه بررسی هر پیشنهاد در جدول زیر نمایش داده می‌شود. تنظیم مدل در <Link href="/settings/integrations">اتصال هوش مصنوعی</Link> است.</p>
    {policy && <>
      <p>وضعیت: {policy.enabled ? "فعال" : "غیرفعال"}{policy.provider && <> — ارائه‌دهنده: <span dir="ltr">{policy.provider}</span>، مدل: <span dir="ltr">{policy.model}</span></>}</p>
      <p>تحلیل فقط روی نسخهٔ داخلی با مدل محلی انجام می‌شود.</p>
      <div className="dialog-actions"><button type="button" className="button button-secondary" disabled={busy} onClick={() => void save(!policy.enabled)}>{policy.enabled ? "غیرفعال کردن تحلیل ساختار" : "فعال کردن تحلیل ساختار"}</button></div>
    </>}
    {loadError && <p className="form-error" role="alert">{loadError}</p>}{error && <p className="form-error" role="alert">{error}</p>}{message && <p role="status">{message}</p>}
    <h4>وضعیت اجراها</h4>
    <p>در این بخش، وضعیت و پیشنهادها هر ۱۵ ثانیه هنگام باز بودن این تب به‌روزرسانی می‌شوند.{lastRefresh && <> آخرین به‌روزرسانی: {lastRefresh.toLocaleTimeString("fa-IR")}.</>}</p>
    {refreshError && <p className="form-error" role="status">{refreshError}</p>}
    <button type="button" className="button button-secondary" disabled={busy} onClick={() => { setError(""); void Promise.all([loadPolicy(), loadJobs(), loadProposals()]).then(() => { setLoadError(""); setRefreshError(""); setLastRefresh(new Date()); }).catch((reason) => setRefreshError(reason instanceof Error ? reason.message : "دریافت وضعیت ممکن نشد.")); }}>به‌روزرسانی وضعیت و پیشنهادها</button>
    <div className="table-wrap"><table><thead><tr><th>وضعیت</th><th>تعداد تلاش</th><th>آخرین خطا</th><th>زمان ثبت</th><th>زمان پایان</th><th>عملیات</th></tr></thead><tbody>{jobs?.items.map((item) => <tr key={item.id}><td>{jobStatuses[item.status] ?? `وضعیت ${item.status}`}</td><td>{item.attempts.toLocaleString("fa-IR")}</td><td>{crawlerErrorDescription(item.lastErrorCode) && <div>{crawlerErrorDescription(item.lastErrorCode)}</div>}<span dir="ltr">{item.lastErrorCode || "—"}</span></td><td>{new Date(item.createdAt).toLocaleString("fa-IR")}</td><td>{item.completedAt ? new Date(item.completedAt).toLocaleString("fa-IR") : "—"}</td><td>{item.status === "DeadLetter" && <button type="button" className="button" disabled={busy} onClick={() => void retry(item.id)} title="ممکن است مجدداً هزینه ارائه‌دهنده محاسبه شود">تلاش مجدد</button>}</td></tr>)}</tbody></table>{jobs?.items.length === 0 && <div className="empty-state">اجرایی ثبت نشده است.</div>}</div>
    {jobs && <Pagination page={jobs.page} pageSize={jobs.pageSize} total={jobs.totalCount} onPageChange={setJobPage} />}
    <h4>پیشنهادهای ساختار</h4>
    <p>فعال بودن تحلیل فقط اجازه تولید پیشنهاد است. هر پیشنهاد جداگانه ارزیابی می‌شود و تنها قواعد فعال در خزش استفاده می‌شوند؛ نتیجه ارزیابی و علت وضعیت هر نسخه در جدول آمده است.</p>
    <div className="table-wrap"><table><thead><tr><th>صفحه</th><th>نوع صفحه</th><th>وضعیت پروفایل</th><th>نتیجه اعتبارسنجی</th><th>نسخه منبع</th><th>مدل</th><th>تاریخ</th><th>عملیات</th></tr></thead><tbody>{proposals?.items.map((item) => <tr key={item.id}><td dir="ltr">{item.sourceUrl}</td><td>{item.pageType ? pageTypes[item.pageType] ?? item.pageType : "نامشخص"}</td><td><div>{proposalStatus(item)}</div><div>{activationReason(item)}</div></td><td><div>{validationReason(item)}</div>{item.validationConfirmedCount != null && item.validationSampleCount != null && <div>{item.validationConfirmedCount.toLocaleString("fa-IR")} نتیجه تأییدشده از {item.validationSampleCount.toLocaleString("fa-IR")} نمونه</div>}</td><td>{item.sourceRevision.toLocaleString("fa-IR")}</td><td dir="ltr">{item.provider} / {item.model}</td><td>{new Date(item.createdAt).toLocaleString("fa-IR")}</td><td><button type="button" className="button" disabled={busy} onClick={() => void view(item)}>مشاهده پیشنهاد</button></td></tr>)}</tbody></table>{proposals?.items.length === 0 && <div className="empty-state">پیشنهادی ثبت نشده است.</div>}</div>
    {proposals && <Pagination page={proposals.page} pageSize={proposals.pageSize} total={proposals.totalCount} onPageChange={setPage} />}
    {viewed && <section><RuleEvidence {...viewed}/><button type="button" className="button" onClick={() => setViewed(null)}>بستن جزئیات</button></section>}
  </section>;
}
