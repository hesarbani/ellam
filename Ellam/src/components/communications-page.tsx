"use client";
import { useCallback, useEffect, useMemo, useState } from "react";
import { ChannelManager, WhatsAppMedia } from "./channel-manager";
import css from "./channel-manager.module.css";
import { apiFetch } from "@/lib/api";
import { RecordDialog } from "@/components/record-dialog";
import { MessageCircle, MoreVertical, UserRound } from "lucide-react";

type Channel = { id: string; name: string; type: string; direction: string; status: string; notes: string; revision: number };
type Message = { threadKey?: string | null; isExternal?: boolean; canReply?: boolean; id: string; channelId: string | null; channelName: string | null; contactId: string | null; contactName: string | null; direction: string; status: string; subject: string; content: string; sender: string; createdAt: string; revision: number };
type Receipt = { id: string; kind: string; status: string; details: string; actorId: string; occurredAt: string };
const statuses: Record<string, string> = { Disconnected: "قطع", Configured: "تنظیم‌شده", Active: "فعال", Disabled: "غیرفعال", Unread: "خوانده‌نشده", Read: "خوانده‌شده", Draft: "پیش‌نویس", Sending: "در حال ارسال", Sent: "ارسال‌شده", Failed: "ناموفق", Closed: "بسته" };

function Reply({ message, reload, whatsapp }: { message: Message; reload: () => Promise<void>; whatsapp: boolean }) {
  const isComment = message.sender?.startsWith("comment:");
  const [content, setContent] = useState("");
  const [busy, setBusy] = useState(false);
  const [requestId, setRequestId] = useState("");
  const [result, setResult] = useState("");
  const [mediaVersion, setMediaVersion] = useState(0);
  const [failure, setFailure] = useState("");
  async function send(data: FormData) {
    if (busy || !content.trim()) return;
    if (!window.confirm(isComment ? "این پاسخ به‌صورت دیدگاه عمومی در اینستاگرام منتشر می‌شود. ادامه می‌دهید؟" : "پاسخ از طریق " + message.channelName + " برای " + message.sender + " ارسال شود؟")) return;
    setBusy(true); setResult(""); setFailure("");
    try {
      const clientRequestId = requestId || crypto.randomUUID();
      setRequestId(clientRequestId);
      const response = await apiFetch("/api/v1/communications/messages/" + message.id + "/reply", {
        method: "POST", headers: {"Content-Type":"application/json"},
        body: JSON.stringify({content:content.trim(), clientRequestId, mediaType:data.get("mediaType") || null, mediaUrl:data.get("mediaUrl") || null})
      });
      const body = await response.json().catch(() => null);
      if (!response.ok) { setFailure(body?.error || body?.message || "درخواست ارسال پذیرفته نشد. رسید را بررسی کنید."); return; }
      setResult(body?.message || "پاسخ ثبت شد. وضعیت را در صندوق خروجی بررسی کنید.");
      setContent(""); setRequestId("");
      setMediaVersion(v => v + 1);
      await reload();
    } catch { setFailure("وضعیت ارسال مشخص نیست. پیش از تلاش مجدد صندوق خروجی را بررسی کنید."); }
    finally { setBusy(false); }
  }
  return <form className={css.reply} onSubmit={e => {e.preventDefault(); void send(new FormData(e.currentTarget));}}>
    {whatsapp && <fieldset disabled={busy} onChange={()=>setRequestId("")}><WhatsAppMedia key={mediaVersion}/></fieldset>}
    {isComment && <p className={css.error}>این پاسخ به‌صورت دیدگاه عمومی در اینستاگرام منتشر می‌شود.</p>}
    <textarea aria-label="پاسخ" rows={2} placeholder="پاسخ به پیام…" disabled={busy} maxLength={10000} required value={content}
      onChange={e => {setContent(e.target.value); setRequestId(""); setResult(""); setFailure("");}}/>
    <button className="button button-primary" disabled={busy || !content.trim()}>{busy ? "در حال ارسال…" : "ارسال پاسخ"}</button>
    {result && <p role="status" className={css.notice}>{result}</p>}
    {failure && <p role="alert" className={css.error}>{failure}</p>}
  </form>;
}

export function CommunicationsPage({ mode }: { mode: "inbox" | "drafts" | "channels" }) {
  return mode === "channels" ? <ChannelManager/> : <MessageCenter mode={mode} key={mode}/>;
}

function MessageCenter({ mode }: { mode: "inbox" | "drafts" }) {
  const [channels, setChannels] = useState<Channel[]>([]); const [messages, setMessages] = useState<Message[]>([]);
  const [editing, setEditing] = useState<Message | "new" | null>(null); const [error, setError] = useState("");
  const [receiptsFor, setReceiptsFor] = useState<string | null>(null); const [receipts, setReceipts] = useState<Receipt[]>([]);
  const [selectedThreadId, setSelectedThreadId] = useState<string | null>(null);
  const [box, setBox] = useState(mode === "drafts" ? "drafts" : "inbox"); const [loading, setLoading] = useState(true); const [saving, setSaving] = useState(false);

  const load = useCallback(async () => { setLoading(true); setError(""); try {
    const [cr, mr] = await Promise.all([apiFetch("/api/v1/communications/channels"), apiFetch(`/api/v1/communications/messages?box=${box === "inbox" ? "conversations" : box}&pageSize=100`)]);
    if (!cr.ok || !mr.ok) throw new Error("دریافت اطلاعات پیام‌ها و کانال‌ها ناموفق بود.");
    const c = await cr.json() as Channel[]; const m = await mr.json() as { items: Message[] }; setChannels(c); setMessages(m.items);
  } catch (e) { setError(e instanceof Error ? e.message : "ارتباط با سرور برقرار نشد."); } finally { setLoading(false); } }, [box]);
  useEffect(() => { let active = true; const run = async () => { setLoading(true); setError(""); try {
    const [cr, mr] = await Promise.all([apiFetch("/api/v1/communications/channels"), apiFetch(`/api/v1/communications/messages?box=${box === "inbox" ? "conversations" : box}&pageSize=100`)]);
    if (!cr.ok || !mr.ok) throw new Error("دریافت اطلاعات پیام‌ها و کانال‌ها ناموفق بود.");
    const c = await cr.json() as Channel[]; const m = await mr.json() as { items: Message[] }; if (active) { setChannels(c); setMessages(m.items); }
  } catch (e) { if (active) setError(e instanceof Error ? e.message : "ارتباط با سرور برقرار نشد."); } finally { if (active) setLoading(false); } }; void run(); return () => { active = false; }; }, [box]);
  const fields = ["کانال", "شناسه مخاطب", "جهت", "وضعیت", "موضوع", "متن", "فرستنده"];
  const existing = editing !== "new" && editing ? editing : null;
  const record = existing ? { id: existing.id, values: [existing.channelId ?? "", existing.contactId ?? "", existing.direction, existing.status, existing.subject, existing.content, existing.sender] } : undefined;
  async function save(values: string[]) { setSaving(true); setError(""); try {
    const row = { channelId: values[0] || null, contactId: values[1] || null, direction: values[2], status: values[3], subject: values[4], content: values[5], sender: values[6], revision: existing ? existing.revision : undefined };
    const path = "/api/v1/communications/messages";
    const response = await apiFetch(existing ? `${path}/${existing.id}` : path, { method: existing ? "PUT" : "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(row) });
    if (!response.ok) { setError(response.status === 409 ? "اطلاعات هم‌زمان تغییر کرده؛ دوباره بارگذاری کنید." : "ذخیره انجام نشد؛ نقش و ورودی‌ها را بررسی کنید."); return; }
    setEditing(null); await load();
  } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setSaving(false); } }
  async function markRead(item: Message) { try { const r = await apiFetch(`/api/v1/communications/messages/${item.id}`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ channelId: item.channelId, contactId: item.contactId, direction: item.direction, status: item.status === "Unread" ? "Read" : item.status, subject: item.subject, content: item.content, sender: item.sender, revision: item.revision }) }); if (r.ok) await load(); else setError("تغییر وضعیت پیام انجام نشد."); } catch { setError("ارتباط با سرور برقرار نشد."); } }
  async function showReceipts(id: string) { setReceipts([]); setReceiptsFor(id); try { const r = await apiFetch(`/api/v1/communications/messages/${id}/receipts`); if (!r.ok) throw new Error(); setReceipts(await r.json() as Receipt[]); } catch { setError("دریافت رسیدها انجام نشد."); } }
  const title = mode === "drafts" ? "پیش‌نویس پیام‌ها" : box === "outbox" ? "پیام‌های خروجی" : "صندوق ورودی";
  const threads = useMemo(() => {
    const groups = new Map<string, Message[]>();
    for (const message of messages) {
      const key = `${message.threadKey ?? message.contactId ?? (message.sender || message.id)}:${message.channelId ?? "no-channel"}`;
      groups.set(key, [...(groups.get(key) ?? []), message]);
    }
    return [...groups.entries()].map(([id, items]) => ({
      id,
      items: [...items].sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt)),
      latest: [...items].sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt))[0],
    })).sort((a, b) => Date.parse(b.latest.createdAt) - Date.parse(a.latest.createdAt));
  }, [messages]);
  const selectedThread = threads.find((thread) => thread.id === selectedThreadId) ?? threads[0];
  const incoming = selectedThread?.items.findLast(m => m.direction === "Inbound");
  useEffect(() => {
    if (box !== "inbox" || editing || saving) return;
    const controller = new AbortController();
    const timer = window.setInterval(async () => {
      if (document.hidden) return;
      try {
        const response = await apiFetch("/api/v1/communications/messages?box=conversations&pageSize=100", { signal: controller.signal });
        if (response.ok) {
          const data = await response.json() as { items: Message[] };
          if (!controller.signal.aborted) setMessages(data.items);
        }
      } catch { /* The next poll will retry. */ }
    }, 8000);
    return () => { controller.abort(); window.clearInterval(timer); };
  }, [box, editing, saving]);
  return <main className="page-content"><div className="page-heading"><div><div className="eyebrow"><span/> پیام‌ها</div><h1>{title}</h1><p>پیام‌های دریافتی، پیش‌نویس‌ها و رسیدهای ارسال را مدیریت کنید.</p></div><div className="heading-actions"><button className="button button-secondary" onClick={() => void load()}>بازخوانی</button><button className="button button-primary" onClick={() => setEditing("new")}>{mode === "drafts" ? "پیش‌نویس جدید" : "ثبت پیام ورودی"}</button></div></div>
    <div className="notice"><p>ثبت دستی پیام باعث ارسال نمی‌شود. برای ارسال واقعی، در صندوق ورودی از «ارسال پاسخ» استفاده کنید.</p></div>
    {error && <div className="notice" role="alert">{error}</div>}
    {<div className="heading-actions" style={{ margin: "16px 0" }}><button className={`button ${box === "inbox" ? "button-primary" : "button-secondary"}`} onClick={() => setBox("inbox")}>ورودی</button><button className={`button ${box === "drafts" ? "button-primary" : "button-secondary"}`} onClick={() => setBox("drafts")}>پیش‌نویس‌ها</button><button className={`button ${box === "outbox" ? "button-primary" : "button-secondary"}`} onClick={() => setBox("outbox")}>خروجی</button></div>}
    {mode === "inbox" && <section className="conversation-layout" aria-label="گفتگوها">
      <aside className="conversation-list"><div className="conversation-pane-heading"><div><h2>گفتگوها</h2><small>{threads.length.toLocaleString("fa-IR")} مورد</small></div><MessageCircle size={19}/></div>
        {threads.length === 0 && !loading ? <div className="empty-state">گفتگویی ثبت نشده است.</div> : threads.map((thread) => <button type="button" className={`conversation-list-item ${selectedThread?.id === thread.id ? "is-selected" : ""}`} key={thread.id} onClick={() => setSelectedThreadId(thread.id)}>
          <span className="conversation-avatar"><UserRound size={17}/></span><span className="conversation-list-copy"><strong>{thread.latest.contactName ?? thread.latest.sender ?? "مخاطب نامشخص"}</strong><small>{thread.latest.content || thread.latest.subject || "بدون متن"}</small></span><span className="conversation-list-meta"><small>{new Date(thread.latest.createdAt).toLocaleDateString("fa-IR")}</small>{thread.items.some((item) => item.status === "Unread") && <i aria-label="پیام خوانده‌نشده"/>}</span>
        </button>)}
      </aside>
      <section className="conversation-thread"><header className="conversation-thread-header"><div className="conversation-avatar"><UserRound size={19}/></div><div><strong>{selectedThread?.latest.contactName ?? selectedThread?.latest.sender ?? "گفتگو را انتخاب کنید"}</strong><small>{selectedThread?.latest.channelName ?? "کانال مشخص نشده"}</small></div><button type="button" className="icon-button" aria-label="گزینه‌های گفتگو" title="گزینه‌های گفتگو"><MoreVertical size={18}/></button></header>
        <div className="conversation-history">{loading ? <div className="empty-state">در حال دریافت پیام‌ها...</div> : !selectedThread ? <div className="empty-state">برای دیدن پیام‌ها یک گفتگو را انتخاب کنید.</div> : selectedThread.items.map((item) => <article key={item.id} className={`message-bubble ${item.direction === "Outbound" ? "message-outbound" : "message-inbound"}`}>
          <small>{item.direction === "Outbound" ? "پاسخ کارشناس" : item.contactName || item.sender || "دریافتی"}</small><p>{item.content || item.subject || "پیام بدون متن"}</p><time>{new Date(item.createdAt).toLocaleTimeString("fa-IR", { hour: "2-digit", minute: "2-digit" })}</time>
          <div className="message-bubble-actions">{item.status === "Unread" && <button type="button" onClick={() => void markRead(item)}>خوانده شد</button>}<button type="button" onClick={() => void showReceipts(item.id)}>رسید</button>{!item.isExternal && !["Sent","Closed","Sending"].includes(item.status) && <button type="button" onClick={() => setEditing(item)}>ویرایش</button>}</div>
        </article>)}</div>
        {box === "inbox" && incoming?.canReply
          ? <Reply key={selectedThread?.id} message={incoming} reload={load} whatsapp={channels.some(c=>c.id===incoming.channelId && c.type==="WhatsApp")}/>
          : <div className="conversation-reply-locked" role="note">پاسخ مستقیم فقط برای پیام ورودی قابل پاسخ در کانال فعال در دسترس است.</div>}
      </section>
      <aside className="conversation-details"><div className="conversation-details-icon"><UserRound size={24}/></div><h3>{selectedThread?.latest.contactName ?? selectedThread?.latest.sender ?? "اطلاعات مخاطب"}</h3><p>پروندهٔ گفتگو</p><dl><div><dt>کانال</dt><dd>{selectedThread?.latest.channelName ?? "ثبت نشده"}</dd></div><div><dt>شناسه مخاطب</dt><dd>{selectedThread?.latest.contactId ?? "ثبت نشده"}</dd></div><div><dt>وضعیت</dt><dd>{selectedThread ? statuses[selectedThread.latest.status] ?? selectedThread.latest.status : "—"}</dd></div><div><dt>تعداد پیام‌ها</dt><dd>{selectedThread?.items.length.toLocaleString("fa-IR") ?? "۰"}</dd></div><div><dt>آخرین پیام</dt><dd>{selectedThread ? new Date(selectedThread.latest.createdAt).toLocaleString("fa-IR") : "—"}</dd></div></dl>
      </aside>
    </section>}
    {mode !== "inbox" && <section className="panel table-panel"><div className="panel-header"><div><h2>فهرست پیام‌ها</h2><p>{messages.length.toLocaleString("fa-IR")} مورد</p></div></div><div className="table-wrap"><table><thead><tr><th>موضوع و متن</th><th>مخاطب/فرستنده</th><th>کانال</th><th>وضعیت</th><th>زمان</th><th>عملیات</th></tr></thead><tbody>{messages.map(m => <tr key={m.id}><td><strong>{m.subject}</strong><br/>{m.content}</td><td>{m.contactName ?? m.sender ?? "—"}</td><td>{m.channelName ?? "—"}</td><td>{statuses[m.status] ?? m.status}</td><td>{new Date(m.createdAt).toLocaleString("fa-IR")}</td><td><div className="row-actions"><button className="button button-secondary" onClick={() => setEditing(m)}>ویرایش</button>{m.status === "Unread" && <button className="button button-secondary" onClick={() => void markRead(m)}>خوانده شد</button>}<button className="button button-secondary" onClick={() => void showReceipts(m.id)}>رسیدها</button></div></td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : messages.length === 0 ? <div className="empty-state">پیامی ثبت نشده است.</div> : null}</div></section>}
    {editing && <RecordDialog key={editing === "new" ? `${mode}-new` : editing.id} title={editing === "new" ? "پیام جدید" : `ویرایش ${editing.subject}`} fields={fields} statusOptions={[]} sample={false} saving={saving} externalError={error} fieldOptions={{ کانال: channels.map(c => c.id), جهت: ["Inbound", "Outbound"], وضعیت: ["Unread", "Read", "Draft", "Sent", "Failed", "Closed"] }} fieldExtras={{ کانال: <small>کانال را انتخاب کنید؛ ID مخاطب اختیاری است. این فرم فقط برای ثبت دستی است.</small>, وضعیت: <small>Sent فقط ثبت دستی است، رسید تحویل ایجاد نمی‌کند.</small> }} multilineFields={{ متن: 10000 }} optionalFields={["کانال", "شناسه مخاطب", "فرستنده"]} record={record} onClose={() => { setEditing(null); setError(""); }} onSave={values => { if (!saving) void save(values); }} />}
    {receiptsFor && <dialog open className="record-dialog"><div className="dialog-header"><div><h2>رسیدهای ثبت‌شده</h2><p>نوع رسید را بررسی کنید. ثبت دستی به معنی تحویل نیست.</p></div><button className="button button-secondary" onClick={() => setReceiptsFor(null)}>بستن</button></div><div className="table-wrap"><table><thead><tr><th>نوع</th><th>وضعیت</th><th>جزئیات</th><th>ثبت‌کننده</th><th>زمان</th></tr></thead><tbody>{receipts.map(r => <tr key={r.id}><td>{r.kind}</td><td>{statuses[r.status] ?? r.status}</td><td>{r.details}</td><td>{r.actorId}</td><td>{new Date(r.occurredAt).toLocaleString("fa-IR")}</td></tr>)}</tbody></table>{receipts.length === 0 && <div className="empty-state">رسیدی ثبت نشده است.</div>}</div></dialog>}
  </main>;
}
