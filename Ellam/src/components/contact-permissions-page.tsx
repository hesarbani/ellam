"use client";
import { audienceLabel } from "@/config/navigation";

import { useEffect, useRef, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";
import { X } from "lucide-react";

type Contact = { id: string; name: string; businessPhone: string; doNotContact: boolean };
type Permission = { id: string; channel: "Sms" | "Email"; purpose: string; decision: "Granted" | "Revoked"; evidence: string; actorId: string; recordedAt: string };
type PageResult<T> = { items: T[]; total: number; page: number; pageSize: number };

function errorMessage(status: number) {
  if (status === 401) return "نشست شما منقضی شده است؛ دوباره وارد شوید.";
  if (status === 403) return "نقش شما مجوز این عملیات را ندارد.";
  return "دریافت اطلاعات انجام نشد؛ اتصال سرور را بررسی کنید.";
}

export function ContactPermissionsPage() {
  const eventDialog = useRef<HTMLDialogElement>(null);
  const [eventDialogOpen, setEventDialogOpen] = useState(false);
  const [contacts, setContacts] = useState<Contact[]>([]);
  const [selected, setSelected] = useState("");
  const [contact, setContact] = useState<Contact | null>(null);
  const [contactPage, setContactPage] = useState(1);
  const [contactTotal, setContactTotal] = useState(0);
  const [searchInput, setSearchInput] = useState("");
  const [contactSearch, setContactSearch] = useState("");
  const [history, setHistory] = useState<Permission[]>([]);
  const [historyPage, setHistoryPage] = useState(1);
  const [historyTotal, setHistoryTotal] = useState(0);
  const [historyVersion, setHistoryVersion] = useState(0);
  const [loadingContacts, setLoadingContacts] = useState(true);
  const [loadingHistory, setLoadingHistory] = useState(false);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const [channel, setChannel] = useState("");
  const [decision, setDecision] = useState("");
  const [purpose, setPurpose] = useState("");
  const [evidence, setEvidence] = useState("");
  const [saving, setSaving] = useState(false);
  const [canEdit, setCanEdit] = useState(false);
  const [contactLoading, setContactLoading] = useState(false);
  const [contactError, setContactError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    apiFetch("/api/v1/auth/me", { signal: controller.signal }).then(async (response) => {
      if (!response.ok) return;
      const user: { roles: string[] } = await response.json();
      if (!controller.signal.aborted) setCanEdit(user.roles.includes("Owner") || user.roles.includes("Admin"));
    }).catch(() => {});
    return () => controller.abort();
  }, []);

  useEffect(() => { const dialog = eventDialog.current; if (eventDialogOpen) dialog?.showModal(); else dialog?.close(); return () => dialog?.close(); }, [eventDialogOpen]);

  useEffect(() => {
    if (!selected) return;
    const controller = new AbortController();
    async function loadContact() {
      setContactLoading(true); setContactError("");
      try {
        const response = await apiFetch(`/api/v1/contacts/${selected}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (!response.ok) { setContactError(response.status === 404 ? "مخاطب دیگر وجود ندارد؛ مخاطب دیگری انتخاب کنید." : errorMessage(response.status)); return; }
        const current: Contact = await response.json();
        if (!controller.signal.aborted) { setContact(current); if (current.doNotContact) setDecision((value) => value === "Granted" ? "" : value); }
      } catch { if (!controller.signal.aborted) setContactError("دریافت وضعیت فعلی مخاطب ممکن نشد."); }
      finally { if (!controller.signal.aborted) setContactLoading(false); }
    }
    void loadContact();
    return () => controller.abort();
  }, [selected]);

  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      setLoadingContacts(true);
      try {
        const response = await apiFetch(`/api/v1/lists/contacts?page=${contactPage}&pageSize=20&search=${encodeURIComponent(contactSearch)}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (!response.ok) { setError(errorMessage(response.status)); return; }
        const result: PageResult<Contact> = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (contactPage > last) { setContactPage(last); return; }
        setContacts(result.items); setContactTotal(result.total);
      } catch { if (!controller.signal.aborted) setError("اتصال به سرور برقرار نشد."); }
      finally { if (!controller.signal.aborted) setLoadingContacts(false); }
    }
    void load();
    return () => controller.abort();
  }, [contactPage, contactSearch]);

  useEffect(() => {
    if (!selected) return;
    const controller = new AbortController();
    async function load() {
      setLoadingHistory(true); setError(""); setHistory([]);
      try {
        const response = await apiFetch(`/api/v1/contacts/${selected}/permissions/paged?page=${historyPage}&pageSize=20`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (!response.ok) { setError(errorMessage(response.status)); return; }
        const result: PageResult<Permission> = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (historyPage > last) { setHistoryPage(last); return; }
        setHistory(result.items); setHistoryTotal(result.total);
      } catch { if (!controller.signal.aborted) setError("دریافت سابقه مجوز ممکن نشد."); }
      finally { if (!controller.signal.aborted) setLoadingHistory(false); }
    }
    void load();
    return () => controller.abort();
  }, [selected, historyPage, historyVersion]);

  async function save(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!selected || !canEdit || contactLoading || contactError || contact?.id !== selected || (contact.doNotContact && decision === "Granted") || !channel || !decision || !purpose.trim() || !evidence.trim() || saving) return;
    setSaving(true); setError(""); setMessage("");
    try {
      const response = await apiFetch(`/api/v1/contacts/${selected}/permissions/`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ channel, decision, purpose: purpose.trim(), evidence: evidence.trim() }),
      });
      if (!response.ok) {
        if (response.status === 400) {
          const data = await response.json().catch(() => null);
          setError(typeof data?.error === "string" ? data.error : "اطلاعات واردشده معتبر نیست.");
        } else setError(errorMessage(response.status));
        return;
      }
      setHistoryPage(1); setHistoryVersion((version) => version + 1); setChannel(""); setDecision(""); setPurpose(""); setEvidence(""); setEventDialogOpen(false);
      setMessage("رویداد مجوز با موفقیت ثبت شد.");
    } catch { setError("ثبت انجام نشد؛ اتصال سرور را بررسی کنید."); }
    finally { setSaving(false); }
  }

  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / {audienceLabel} / رضایت و منع تماس</div>
    <div className="page-heading"><div><div className="eyebrow"><span/> {audienceLabel}</div><h1>رضایت و منع تماس</h1><p>ثبت و مشاهده سابقه مجوز هر مخاطب برای کانال و هدف مشخص.</p></div></div>
    <div className="notice"><div><strong>ثبت مستندات واقعی الزامی است</strong><p>وجود اطلاعات تماس یا ثبت مجوز به‌تنهایی اجازه اجرای کمپین نیست. منع تماس کلی نیز جداگانه اعمال می‌شود.</p></div></div>
    {error && !eventDialogOpen && <div className="notice" role="alert">{error}</div>}
    {message && <div className="notice" role="status">{message}</div>}
    <section className="panel"><div className="panel-header"><div><h2>انتخاب مخاطب</h2><p>برای مشاهده سابقه و ثبت رویداد، مخاطب را انتخاب کنید.</p></div></div>
      <form onSubmit={(event) => { event.preventDefault(); setContactPage(1); setContactSearch(searchInput.trim()); }} className="dialog-fields"><label className="form-field">جستجوی مخاطب<input maxLength={150} value={searchInput} onChange={(event) => setSearchInput(event.target.value)} placeholder="نام، شماره یا سمت"/></label><button className="button button-secondary" type="submit">جستجو</button></form>
      <div className="dialog-fields"><label className="form-field">مخاطب<select value={selected} disabled={saving || loadingContacts} onChange={(event) => { const item = contacts.find((entry) => entry.id === event.target.value) ?? (contact?.id === event.target.value ? contact : null); setEventDialogOpen(false); setContact(item); setContactError(""); setContactLoading(Boolean(event.target.value)); setSelected(event.target.value); setHistory([]); setHistoryPage(1); setError(""); setMessage(""); setChannel(""); setDecision(""); setPurpose(""); setEvidence(""); }}><option value="">{loadingContacts ? "در حال دریافت..." : "انتخاب کنید"}</option>{contact && !contacts.some((item) => item.id === contact.id) && <option value={contact.id}>{contact.name} · {contact.businessPhone || contact.id}</option>}{contacts.map((item) => <option key={item.id} value={item.id}>{item.name} · {item.businessPhone || item.id}{item.doNotContact ? " · منع تماس کلی" : ""}</option>)}</select></label></div>
      {!loadingContacts && <Pagination page={contactPage} pageSize={20} total={contactTotal} onPageChange={setContactPage}/>}
    </section>
    {selected && <>{contactLoading ? <div className="notice" role="status">در حال دریافت وضعیت فعلی مخاطب...</div> : contactError ? <div className="notice" role="alert">{contactError}</div> : contact?.id === selected && <div className="notice"><p>وضعیت منع تماس کلی: {contact.doNotContact ? "ثبت شده" : "ثبت نشده"}. نبود منع تماس به معنی رضایت برای ارتباط نیست.</p></div>}<section className="panel table-panel"><div className="panel-header"><div><h2>سابقه مجوز</h2><p>رویدادهای ثبت‌شده برای {contact?.name}</p></div></div><div className="table-wrap"><table><thead><tr><th>زمان ثبت</th><th>کانال</th><th>هدف</th><th>تصمیم</th><th>مستندات</th><th>ثبت‌کننده</th></tr></thead><tbody>{history.map((record) => <tr key={record.id}><td>{new Date(record.recordedAt).toLocaleString("fa-IR")}</td><td>{record.channel === "Sms" ? "پیامک" : "ایمیل"}</td><td>{record.purpose}</td><td>{record.decision === "Granted" ? "اجازه ثبت‌شده" : "لغو اجازه"}</td><td>{record.evidence}</td><td>{record.actorId}</td></tr>)}</tbody></table>{loadingHistory ? <div className="empty-state">در حال دریافت...</div> : !error && !history.length ? <div className="empty-state">سابقه‌ای ثبت نشده است.</div> : null}</div>{!loadingHistory && !error && <Pagination page={historyPage} pageSize={20} total={historyTotal} onPageChange={setHistoryPage}/>}</section>
    {canEdit && <section className="panel"><div className="panel-header"><div><h2>ثبت رویداد مجوز</h2><p>فقط مالک یا مدیر می‌تواند رویداد جدید ثبت کند. سوابق قبلی حذف یا ویرایش نمی‌شوند.</p></div><button type="button" className="button button-primary" disabled={saving || loadingHistory || contactLoading || Boolean(contactError) || contact?.id !== selected} onClick={() => { setError(""); setEventDialogOpen(true); }}>ثبت رویداد جدید</button></div></section>}
    <dialog ref={eventDialog} className="record-dialog" aria-labelledby="permission-dialog-title" onCancel={event => { event.preventDefault(); if (!saving) setEventDialogOpen(false); }}><form onSubmit={save}><div className="dialog-header"><div><h2 id="permission-dialog-title">ثبت رویداد مجوز</h2><p>برای {contact?.name} · مستند واقعی ثبت کنید؛ این رویداد به‌تنهایی مجوز اجرای کمپین نیست.</p></div><button type="button" className="icon-button" disabled={saving} onClick={() => setEventDialogOpen(false)} aria-label="بستن"><X size={20}/></button></div><div className="dialog-fields">
      <label className="form-field">کانال <select disabled={saving} required value={channel} onChange={(e) => setChannel(e.target.value)}><option value="">انتخاب کنید</option><option value="Sms">پیامک</option><option value="Email">ایمیل</option></select></label>
      <label className="form-field">تصمیم <select disabled={saving} required value={decision} onChange={(e) => setDecision(e.target.value)}><option value="">انتخاب کنید</option><option value="Granted" disabled={contact?.doNotContact}>ثبت اجازه</option><option value="Revoked">لغو اجازه</option></select></label>
      <label className="form-field">هدف <input disabled={saving} required maxLength={100} value={purpose} onChange={(e) => setPurpose(e.target.value)} placeholder="هدف مشخص ارتباط"/></label>
      <label className="form-field">مستندات <input disabled={saving} required maxLength={1000} value={evidence} onChange={(e) => setEvidence(e.target.value)} placeholder="منبع یا توضیح مستند رضایت یا لغو"/></label>
    </div>{error && <p className="form-error" role="alert">{error}</p>}<div className="dialog-actions"><button className="button button-secondary" type="button" disabled={saving} onClick={() => setEventDialogOpen(false)}>انصراف</button><button className="button button-primary" disabled={saving || loadingHistory || contactLoading || Boolean(contactError) || contact?.id !== selected} type="submit">{saving ? "در حال ثبت..." : "ثبت رویداد"}</button></div></form></dialog></>}
  </main>;
}
