"use client";
import { useState, useRef, useEffect } from "react";
import { apiFetch } from "@/lib/api";

type Contact = { id: string; businessPhone: string; name: string; doNotContact: boolean };
type RequestBody = { contactId: string; recipient: string; content: string; subject: string; purpose: string; clientRequestId: string };
type Props = { name: string; base: string; close: () => void; sent: (message: string) => void };

function ContactLookup() {
  const [query, setQuery] = useState({ search:"", page:1 });
  const [result, setResult] = useState<{ items: Contact[]; total: number; query: typeof query; error?: string }>();
  const [recipient, setRecipient] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    const timer = setTimeout(async () => {
      try {
        const response = await apiFetch("/api/v1/lists/contacts?pageSize=20&page=" + query.page + "&search=" + encodeURIComponent(query.search), {signal:controller.signal});
        if (!response.ok) throw Error();
        const data = await response.json();
        if (!controller.signal.aborted) setResult({...data, query});
      } catch {
        if (!controller.signal.aborted) setResult({items:[], total:0, query, error:"فهرست مخاطبان دریافت نشد."});
      }
    }, 250);
    return () => {clearTimeout(timer); controller.abort();};
  }, [query]);
  const current = result?.query === query ? result : null;
  function change(page: number, search = query.search) {
    setRecipient("");
    setQuery({page, search});
  }
  return <>
    <label className="form-field">جست‌وجوی مخاطب<input type="search" maxLength={100} value={query.search} onChange={e => change(1,e.target.value)}/></label>
    <label className="form-field">مخاطب
      <select key={query.page + ":" + query.search} name="contactId" required defaultValue="" onChange={e => setRecipient(current?.items.find(c => c.id === e.target.value)?.businessPhone || "")}>
        <option value="">{!current ? "در حال دریافت…" : current.error || (current.total ? "انتخاب کنید" : "مخاطبی پیدا نشد")}</option>
        {current?.items.map(c => <option key={c.id} value={c.id} disabled={c.doNotContact || !c.businessPhone}>
          {c.name} · {c.businessPhone || "بدون شماره"} {c.doNotContact && "(منع تماس)"}
        </option>)}
      </select>
    </label>
    {current && (current.total > 20 || query.page > 1) && <div>
      <button type="button" className="button button-secondary" disabled={query.page === 1} onClick={() => change(query.page-1)}>قبلی</button>
      {" " + query.page.toLocaleString("fa-IR") + " / " + Math.ceil(current.total / 20).toLocaleString("fa-IR") + " "}
      <button type="button" className="button button-secondary" disabled={query.page*20 >= current.total} onClick={() => change(query.page+1)}>بعدی</button>
    </div>}
    <label className="form-field">شماره مجاز همین مخاطب<input name="recipient" dir="ltr" value={recipient} onChange={e => setRecipient(e.target.value)} required maxLength={16}/></label>
  </>;
}

export function SmsComposer({ name, base, close, sent }: Props) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [pending, setPending] = useState<{ body: RequestBody; enabled: boolean }>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const requestId = useRef("");
  useEffect(() => {
    const element = dialog.current;
    element?.showModal();
    return () => element?.close();
  }, []);
  async function submit(action: "prepare" | "stop" | "send", body: RequestBody) {
    if (busy) return;
    if (action === "send" && !window.confirm("ارسال واقعی پیامک به " + body.recipient + " با هدف «" + body.purpose + "» تأیید شود؟")) return;
    setError(""); setBusy(true);
    try {
      const endpoint = action === "prepare" ? "/sms/prepare" : action === "stop" ? "/sms/" + body.clientRequestId + "/stop" : "/send";
      const response = await apiFetch(base + endpoint, { method:"POST", headers:{"Content-Type":"application/json"},
        body: action === "stop" ? undefined : JSON.stringify(body) });
      const result = await response.json().catch(() => null);
      if (!response.ok) { setError(result?.error || "درخواست پذیرفته نشد."); return; }
      if (action === "prepare") setPending({ body, enabled:result?.enabled === true });
      else sent(action === "stop" ? "درخواست پیامک پیش از ارسال متوقف شد." : result?.message || "صندوق خروجی را بررسی کنید.");
    } catch { setError("پاسخ قطعی دریافت نشد. پیش از تلاش دوباره صندوق خروجی را بررسی کنید."); }
    finally { setBusy(false); }
  }
  return <dialog ref={dialog} className="record-dialog" aria-labelledby="sms-title" onCancel={e => {e.preventDefault(); if (!busy) close();}}>
    <form onSubmit={e => {
      e.preventDefault();
      if (busy || pending) return;
      const data = new FormData(e.currentTarget);
      const field = (key: string) => String(data.get(key) || "").trim();
      requestId.current ||= crypto.randomUUID();
      void submit("prepare", {contactId:field("contactId"), recipient:field("recipient"), purpose:field("purpose"),
        subject:field("subject"), content:field("content"), clientRequestId:requestId.current});
    }} onChange={() => {requestId.current = "";}}>
      <div className="dialog-header"><div><h2 id="sms-title">پیامک مستقل · {name}</h2>
        <p>هدف باید دقیقاً با مجوز ثبت‌شده مطابقت داشته باشد. بررسی رضایت پیامک ارسال نمی‌کند.</p></div></div>
      {pending ? <div className="dialog-fields">
        <p>گیرنده <bdi>{pending.body.recipient}</bdi> · هدف {pending.body.purpose}</p>
        <p>{pending.body.subject}</p><p style={{whiteSpace:"pre-wrap",overflowWrap:"anywhere"}}>{pending.body.content}</p>
        <p role="status">{pending.enabled ? "رضایت تأیید شد. تا ۱۰ دقیقه امکان تأیید نهایی دارید. مجوز در لحظه ارسال دوباره بررسی می‌شود." : "رضایت تأیید شد. ارسال واقعی این حساب غیرفعال است."}</p>
      </div> : <fieldset className="record-fieldset" disabled={busy}><div className="dialog-fields">
        <ContactLookup/>
        <label className="form-field">هدف مجاز<input name="purpose" required maxLength={100}/></label>
        <label className="form-field">موضوع<input name="subject" required maxLength={200}/></label>
        <label className="form-field">متن پیام<textarea name="content" rows={4} required maxLength={10000}/></label>
      </div></fieldset>}
      {error && <p className="form-error" role="alert">{error}</p>}
      <div className="dialog-actions">
        <button type="button" className="button button-secondary" disabled={busy} onClick={close}>بستن</button>
        {pending ? <>
          <button type="button" className="button button-secondary" disabled={busy} onClick={() => void submit("stop",pending.body)}>توقف درخواست</button>
          {pending.enabled && <button type="button" className="button button-primary" disabled={busy} onClick={() => void submit("send",pending.body)}>تأیید و ارسال واقعی</button>}
        </> : <button className="button button-primary" disabled={busy}>بررسی رضایت و پیش‌نمایش</button>}
      </div>
    </form>
  </dialog>;
}
