"use client";
import { useEffect, useRef, useState } from "react";
import { Camera, ClipboardList, Globe, Mail, MessageCircle, MessageSquare, MessagesSquare, PenLine, Phone, Plus, RefreshCw, Search, Send, Smartphone, Webhook, X } from "lucide-react";
import { apiFetch, API_URL } from "@/lib/api";
import css from "./channel-manager.module.css";
import { SmsComposer } from "./sms-composer";

const providers = [
  ["WhatsApp", "واتساپ", MessageCircle, "#168356"],
  ["Telegram", "تلگرام", Send, "#1684c4"],
  ["Instagram", "اینستاگرام", Camera, "#c44176"],
  ["Bale", "بله", MessageSquare, "#148980"],
  ["Eitaa", "ایتا", Send, "#bf640a"],
  ["Rubika", "روبیکا", MessagesSquare, "#7352c7"],
  ["Sms", "پیامک", Smartphone, "#6270ba"],
  ["Email", "ایمیل", Mail, "#3165a4"],
  ["Phone", "تلفن و VoIP", Phone, "#328068"],
  ["LiveChat", "چت آنلاین", MessagesSquare, "#7849bd"],
  ["WebForm", "فرم وب‌سایت", ClipboardList, "#0b8188"],
  ["Webhook", "API و وب‌هوک", Webhook, "#585bb0"],
  ["Messaging", "پیام‌رسان دیگر", Globe, "#696389"],
  ["Manual", "ثبت دستی", PenLine, "#5e697c"],
] as const;
const directions: Record<string, string> = { Inbound: "ورودی", Outbound: "خروجی", Both: "دوطرفه" };
const statuses: Record<string, string> = { Disconnected: "قطع", Configured: "در انتظار فعال‌سازی", Active: "فعال", Disabled: "متوقف" };
const path = "/api/v1/communications/channels";
const format = (n: number) => n.toLocaleString("fa-IR");
type Account = {
  id: string; name: string; type: string; direction: string; status: string; revision: number;
  notes: string; inboundToday: number; outboundToday: number; configured: boolean;
  workStart?: string; workEnd?: string; assignedTo?: string; setupKeys?: string[];
  lastError?: string; dailyLimit: number; intervalSeconds: number;
};
type Draft = { type: string; account?: Account };

function Editor({ draft: { account, type }, busy, error, close, save }: {
  draft: Draft; busy: boolean; error: string; close: () => void; save: (data: FormData) => void;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const modal = ref.current;
    modal?.showModal();
    return () => modal?.close();
  }, []);
  const label = providers.find(p => p[0] === type)?.[1];
  return <dialog ref={ref} className="record-dialog" aria-labelledby="account-heading"
    onCancel={e => { e.preventDefault(); if (!busy) close(); }}>
    <form onSubmit={e => { e.preventDefault(); save(new FormData(e.currentTarget)); }}>
      <div className="dialog-header">
        <div><h2 id="account-heading">{account ? "ویرایش" : "افزودن"} حساب {label}</h2>
          <p>برای هر شماره یا حساب، یک نام یکتا انتخاب کنید.</p>
        </div>
        <button type="button" className="icon-button" disabled={busy} onClick={close} aria-label="بستن"><X size={18}/></button>
      </div>
      <fieldset className="record-fieldset" disabled={busy}>
        <div className="dialog-fields">
          <label className="form-field">نام حساب<input name="name" required maxLength={120} defaultValue={account?.name} placeholder={label + " فروش"}/></label>
          <label className="form-field">جهت ارتباط
            <select name="direction" defaultValue={account?.direction ?? (type === "WebForm" ? "Inbound" : "Both")}>
              {Object.entries(directions).filter(([key]) => type === "LiveChat" ? key === "Both" : type !== "WebForm" || key === "Inbound").map(([key,value]) => <option key={key} value={key}>{value}</option>)}
            </select>
          </label>
          <label className="form-field">سقف ارسال روزانه<input name="dailyLimit" type="number" min={1} max={10000} required defaultValue={account?.dailyLimit ?? 100}/></label>
          <label className="form-field">فاصله ارسال‌ها (ثانیه)<input name="intervalSeconds" type="number" min={0} max={86400} required defaultValue={account?.intervalSeconds ?? 2}/></label>
          <label className="form-field">شروع کار (تهران)<input name="workStart" type="time" defaultValue={account?.workStart ?? ""}/></label>
          <label className="form-field">پایان کار (تهران)<input name="workEnd" type="time" defaultValue={account?.workEnd ?? ""}/></label>
          <label className="form-field">نام کاربری مسئول<input name="assignedTo" maxLength={100} defaultValue={account?.assignedTo ?? ""}/></label>
          <label className="form-field">توضیحات<textarea name="notes" rows={2} maxLength={1000} defaultValue={account?.notes} placeholder="کلید دسترسی و رمز را اینجا ننویسید."/></label>
        </div>
      </fieldset>
      {error && <p className="form-error" role="alert">{error}</p>}
      <div className="dialog-actions">
        <button type="button" className="button button-secondary" disabled={busy} onClick={close}>انصراف</button>
        <button className="button button-primary" disabled={busy}>{busy ? "در حال ذخیره…" : "ذخیره حساب"}</button>
      </div>
    </form>
  </dialog>;
}

function Setup({ account }: {account: Account}) {
  const site = ["WebForm", "LiveChat"].includes(account.type);
  const url = site ? window.location.origin + "/connect/" + account.id : (API_URL || window.location.origin) + "/api/v1/communications/hooks/" + account.id;
  return <details className={css.setup}>
    <summary>راهنمای اتصال</summary>
    {site ? <>
      <p>پس از فعال‌سازی، این صفحه را باز کنید یا نشانی آن را در سایت خود قرار دهید.</p>
      <a dir="ltr" href={url} target="_blank" rel="noreferrer">{url}</a>
    </> : <>
      <p>مدیر سرور باید کلیدهای این حساب را در تنظیمات محرمانهٔ بک‌اند در این مسیر قرار دهد.</p>
      <code dir="ltr">Communications:Accounts:{account.id}</code>
      {account.setupKeys?.map(k => <code key={k} dir="ltr">{k}</code>)}
      {account.type === "Sms" && <p>برای کاوه‌نگار به جای تنظیمات تویلیو، کلید KavenegarKey و شمارهٔ From را وارد کنید.</p>}
      {account.direction !== "Inbound" && <p>برای شروع گفتگو، شناسهٔ هر گیرندهٔ مجاز را در AllowedRecipients با شمارهٔ جداگانه، از صفر به بعد، ثبت کنید.</p>}
      {account.direction !== "Outbound" && <>
        <p>نشانی دریافت رویدادها برای سرویس‌دهنده به دامنهٔ عمومی HTTPS نیاز دارد.</p>
        <code dir="ltr">{url}</code>
      </>}
      <p>پس از تنظیم سرویس‌دهنده و راه‌اندازی دوبارهٔ بک‌اند، اتصال را آزمایش کنید.</p>
    </>}
  </details>;
}

export function WhatsAppMedia() {
  const [type, setType] = useState("");
  return <>
    <label className="form-field">پیوست واتساپ
      <select name="mediaType" value={type} onChange={event => setType(event.target.value)}>
        <option value="">بدون پیوست</option><option value="image">عکس</option><option value="document">سند یا کاتالوگ</option>
      </select>
    </label>
    {type && <label className="form-field">نشانی عمومی فایل
      <input type="url" required pattern="https://.+" dir="ltr" name="mediaUrl" placeholder="https://" maxLength={2048}/>
    </label>}
  </>;
}

function Compose({ account, close, sent }: { account: Account; close: () => void; sent: (message: string) => void }) {
  if (account.type === "Sms") return <SmsComposer name={account.name} base={path + "/" + account.id} close={close} sent={sent}/>;
  return <GeneralComposer account={account} close={close} sent={sent}/>;
}

function GeneralComposer({ account, close, sent }: { account: Account; close: () => void; sent: (message: string) => void }) {
  const ref = useRef<HTMLDialogElement>(null);
  const [requestId, setRequestId] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    const dialog = ref.current;
    dialog?.showModal();
    return () => dialog?.close();
  }, []);
  async function send(data: FormData) {
    const recipient = String(data.get("recipient")).trim();
    const publicComment = account.type === "Instagram" && recipient.startsWith("comment:");
    if (busy || !window.confirm(publicComment ? "این پاسخ به صورت عمومی در اینستاگرام منتشر شود؟" : "ارسال واقعی از حساب «" + account.name + "» به «" + recipient + "» انجام شود؟")) return;
    setBusy(true); setError("");
    try {
      const clientRequestId = requestId || crypto.randomUUID();
      setRequestId(clientRequestId);
      const response = await apiFetch(path + "/" + account.id + "/send", {
        method:"POST", headers:{"Content-Type":"application/json"},
        body: JSON.stringify({recipient, subject:data.get("subject"), content:data.get("content"), clientRequestId,
          mediaType:data.get("mediaType") || null, mediaUrl:data.get("mediaUrl") || null})
      });
      const body = await response.json().catch(() => null);
      if (!response.ok) { setError(body?.error || body?.message || "درخواست پذیرفته نشد. مجوز و تنظیمات را بررسی کنید."); return; }
      sent(body?.message || "پیام ثبت شد. وضعیت را در صندوق خروجی بررسی کنید.");
    } catch { setError("وضعیت ارسال مشخص نیست. پیش از تلاش مجدد صندوق خروجی را بررسی کنید."); }
    finally { setBusy(false); }
  }
  return <dialog ref={ref} className="record-dialog" aria-labelledby="compose-title" onCancel={e => { e.preventDefault(); if (!busy) close(); }}>
    <form onSubmit={e => { e.preventDefault(); void send(new FormData(e.currentTarget)); }} onChange={() => setRequestId("")}>
      <div className="dialog-header">
        <div><h2 id="compose-title">ارسال از {account.name}</h2><p>فقط گیرندگان مجاز در تنظیمات سرور قابل انتخاب‌اند. رضایت مخاطب را پیش از ارسال بررسی کنید.</p></div>
        <button type="button" className="icon-button" disabled={busy} onClick={close} aria-label="بستن"><X size={18}/></button>
      </div>
      <fieldset className="record-fieldset" disabled={busy}><div className="dialog-fields">
        <label className="form-field">شناسه، شماره یا نشانی گیرنده<input dir="ltr" name="recipient" required maxLength={254}/></label>
        <label className="form-field">موضوع<input name="subject" required maxLength={200}/></label>
        {account.type === "WhatsApp" && !account.setupKeys?.includes("BridgeUrl") && <WhatsAppMedia/>}
        <label className="form-field">متن پیام<textarea name="content" rows={5} required maxLength={10000}/></label>
      </div></fieldset>
      {error && <p className="form-error" role="alert">{error}</p>}
      <div className="dialog-actions">
        <button type="button" className="button button-secondary" disabled={busy} onClick={close}>انصراف</button>
        <button className="button button-primary" disabled={busy}>{busy ? "در حال ارسال…" : "ارسال پیام"}</button>
      </div>
    </form>
  </dialog>;
}

export function ChannelManager() {
  const [compose, setCompose] = useState<Account | null>(null);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [query, setQuery] = useState("");
  const [draft, setDraft] = useState<Draft | null>(null);
  const [busy, setBusy] = useState(true);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  async function fetchAccounts(signal?: AbortSignal) {
    const response = await apiFetch(path, {signal});
    if (!response.ok) throw new Error("دریافت کانال‌ها انجام نشد. ورود و دسترسی حساب را بررسی کنید.");
    return await response.json() as Account[];
  }
  useEffect(() => {
    const controller = new AbortController();
    fetchAccounts(controller.signal).then(data => {
      if (!controller.signal.aborted) setAccounts(data);
    }).catch(() => {
      if (!controller.signal.aborted) setError("دریافت کانال‌ها انجام نشد. ورود و دسترسی حساب را بررسی کنید.");
    }).finally(() => { if (!controller.signal.aborted) setBusy(false); });
    return () => controller.abort();
  }, []);
  function edit(value: Draft | null) { setError(""); setNotice(""); setDraft(value); }

  async function update(account?: Account, action?: "test" | "toggle" | "save", data?: FormData) {
    if (busy) return;
    setBusy(true); setError(""); setNotice("");
    try {
      if (action) {
        const test = action === "test";
        const status = action === "toggle" ? (account?.status === "Active" ? "Disabled" : "Active") : account?.status ?? "Configured";
        const row = {
          name: data?.get("name") ?? account?.name,
          direction: data?.get("direction") ?? account?.direction,
          notes: data?.get("notes") ?? account?.notes,
          type: account?.type ?? draft?.type, revision: account?.revision, status,
          workStart: (data?.get("workStart") ?? account?.workStart) || null,
          workEnd: (data?.get("workEnd") ?? account?.workEnd) || null,
          assignedTo: (data?.get("assignedTo") ?? account?.assignedTo) || null,
          dailyLimit: Number(data?.get("dailyLimit") ?? account?.dailyLimit),
          intervalSeconds: Number(data?.get("intervalSeconds") ?? account?.intervalSeconds),
        };
        const target = account ? path + "/" + account.id : path;
        const response = await apiFetch(test ? target + "/test" : target, test ? {method:"POST"} : {
          method: account ? "PUT" : "POST", headers: {"Content-Type":"application/json"}, body: JSON.stringify(row)
        });
        const result = await response.json().catch(() => null);
        if (!response.ok) throw new Error(result?.error || result?.message || (response.status === 403 ? "این عملیات به دسترسی مدیر نیاز دارد." : "درخواست انجام نشد. تنظیمات حساب را بررسی کنید."));
        setDraft(null);
        if (action === "save") setQuery("");
        setNotice(result?.message || (test ? "آزمون انجام شد." : "اطلاعات حساب ذخیره شد."));
      }
      setAccounts(await fetchAccounts());
    } catch (e) { setError(e instanceof Error ? e.message : "اتصال به سرور برقرار نشد."); }
    finally { setBusy(false); }
  }
  const matches = (value:string) => value.toLocaleLowerCase().includes(query.trim().toLocaleLowerCase());
  const visible = providers.map(([type,label,Icon,color]) => {
    const all = accounts.filter(c => c.type === type);
    const rows = matches(label) || matches(type) ? all : all.filter(c => matches(c.name));
    if (!matches(label) && !matches(type) && !rows.length) return null;
    return <article className={css.card} key={type}>
      <div className={css.head}>
        <span className={css.icon} style={{color, backgroundColor:color+"14"}}><Icon size={21}/></span>
        <div><h2>{label}</h2><small>{all.length ? format(all.filter(c => c.status === "Active").length)+" فعال از "+format(all.length)+" حساب" : "بدون حساب"}</small></div>
        <button disabled={busy} aria-label={"افزودن حساب "+label} onClick={() => edit({type})}><Plus size={16}/>افزودن</button>
      </div>
      {rows.map(c => <div key={c.id} className={css.account}>
        <div className={css.name}><strong>{c.name}</strong><span data-active={c.status === "Active"}>{statuses[c.status] ?? c.status}</span></div>
        <small>{directions[c.direction]} · دریافت امروز {format(c.inboundToday ?? 0)} · ارسال امروز {format(c.outboundToday ?? 0)}</small>
        {!c.configured && type !== "Manual" && <p>نیازمند تنظیم اتصال</p>}
        {c.assignedTo && <p>مسئول حساب {c.assignedTo}</p>}
        {!!c.lastError && <p className={css.error}>{c.lastError}</p>}
        {type !== "Manual" && <Setup account={c}/>}
        <div className={css.actions}>
          {c.status === "Active" && c.direction !== "Inbound" && !["Manual","WebForm","LiveChat"].includes(type) &&
            <button disabled={busy} onClick={() => setCompose(c)}>ارسال پیام</button>}
          <button disabled={busy} onClick={() => edit({type,account:c})}>ویرایش</button>
          {type !== "Manual" && <button disabled={busy} onClick={() => void update(c,"test")}>تست اتصال</button>}
          <button disabled={busy || (!c.configured && c.status !== "Active" && type !== "Manual")} onClick={() => void update(c,"toggle")}>{c.status === "Active" ? "توقف" : "فعال‌سازی"}</button>
        </div>
      </div>)}
    </article>;
  });
  return <main className="page-content">
    <div className="page-heading">
      <div><div className="eyebrow"><span/>ارتباطات</div><h1>کانال‌ها و اتصال‌ها</h1><p>برای هر کانال حساب بسازید، اتصال را بررسی و سپس حساب را فعال کنید.</p></div>
      <button disabled={busy} className="button button-secondary" onClick={() => void update()}><RefreshCw size={16}/>بازخوانی</button>
    </div>
    <label className={css.search}><Search size={17}/><input aria-label="جستجوی کانال یا حساب" placeholder="جستجوی کانال یا حساب" value={query} onChange={e => setQuery(e.target.value)}/></label>
    {error && !draft && <p className={css.error} role="alert">{error}</p>}
    {notice && <p role="status" className={css.notice}>{notice}</p>}
    {busy && <p role="status">در حال پردازش…</p>}
    <section className={css.grid} aria-label="کانال‌های ارتباطی">{visible.some(Boolean) ? visible : <p>کانال یا حسابی یافت نشد.</p>}</section>
    {draft && <Editor draft={draft} busy={busy} error={error} close={() => edit(null)} save={data => void update(draft.account,"save",data)}/>}
    {compose && <Compose account={compose} close={() => setCompose(null)} sent={message => {
      setCompose(null); void update(); setNotice(message);
    }}/>}
  </main>;
}
