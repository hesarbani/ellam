"use client";
import { useCallback, useEffect, useMemo, useState } from "react";
import { apiFetch } from "@/lib/api";
import { RecordDialog } from "@/components/record-dialog";
import { MessageCircle, MoreVertical, UserRound } from "lucide-react";

type Channel = { id: string; name: string; type: string; direction: string; status: string; notes: string; revision: number };
type Message = { id: string; channelId: string | null; channelName: string | null; contactId: string | null; contactName: string | null; direction: string; status: string; subject: string; content: string; sender: string; createdAt: string; revision: number };
type Receipt = { id: string; kind: string; status: string; details: string; actorId: string; occurredAt: string };
const types: Record<string, string> = { WebForm: "فرم وب‌سایت", Email: "ایمیل", Sms: "پیامک", Phone: "تلفن", Manual: "ثبت دستی", Messaging: "پیام‌رسان" };
const directions: Record<string, string> = { Inbound: "ورودی", Outbound: "خروجی", Both: "دوطرفه" };
const statuses: Record<string, string> = { Disconnected: "قطع", Configured: "تنظیم‌شده", Active: "فعال", Disabled: "غیرفعال", Unread: "خوانده‌نشده", Read: "خوانده‌شده", Draft: "پیش‌نویس", Sent: "ثبت‌شده به‌عنوان ارسال‌شده", Failed: "ناموفق", Closed: "بسته" };

export function CommunicationsPage({ mode }: { mode: "inbox" | "drafts" | "channels" }) {
  const [channels, setChannels] = useState<Channel[]>([]); const [messages, setMessages] = useState<Message[]>([]);
  const [editing, setEditing] = useState<Channel | Message | "new" | null>(null); const [error, setError] = useState("");
  const [receiptsFor, setReceiptsFor] = useState<string | null>(null); const [receipts, setReceipts] = useState<Receipt[]>([]);
  const [selectedThreadId, setSelectedThreadId] = useState<string | null>(null);
  const [box, setBox] = useState(mode === "drafts" ? "drafts" : "inbox"); const [loading, setLoading] = useState(true); const [saving, setSaving] = useState(false);
  const channelMode = mode === "channels";
  const load = useCallback(async () => { setLoading(true); setError(""); try {
    const [cr, mr] = await Promise.all([apiFetch("/api/v1/communications/channels"), apiFetch(`/api/v1/communications/messages?box=${channelMode ? "all" : box}&pageSize=100`)]);
    if (!cr.ok || !mr.ok) throw new Error("دریافت اطلاعات پیام‌ها و کانال‌ها ناموفق بود.");
    const c = await cr.json() as Channel[]; const m = await mr.json() as { items: Message[] }; setChannels(c); setMessages(m.items);
  } catch (e) { setError(e instanceof Error ? e.message : "ارتباط با سرور برقرار نشد."); } finally { setLoading(false); } }, [box, channelMode]);
  useEffect(() => { let active = true; const run = async () => { setLoading(true); setError(""); try {
    const [cr, mr] = await Promise.all([apiFetch("/api/v1/communications/channels"), apiFetch(`/api/v1/communications/messages?box=${channelMode ? "all" : box}&pageSize=100`)]);
    if (!cr.ok || !mr.ok) throw new Error("دریافت اطلاعات پیام‌ها و کانال‌ها ناموفق بود.");
    const c = await cr.json() as Channel[]; const m = await mr.json() as { items: Message[] }; if (active) { setChannels(c); setMessages(m.items); }
  } catch (e) { if (active) setError(e instanceof Error ? e.message : "ارتباط با سرور برقرار نشد."); } finally { if (active) setLoading(false); } }; void run(); return () => { active = false; }; }, [box, channelMode]);
  const fields = channelMode ? ["نام کانال", "نوع", "جهت", "وضعیت", "توضیحات"] : ["کانال", "شناسه مخاطب", "جهت", "وضعیت", "موضوع", "متن", "فرستنده"];
  const existing = editing !== "new" && editing ? editing : null;
  const record = existing ? { id: existing.id, values: channelMode ? [(existing as Channel).name, (existing as Channel).type, (existing as Channel).direction, (existing as Channel).status, (existing as Channel).notes] : [(existing as Message).channelId ?? "", (existing as Message).contactId ?? "", (existing as Message).direction, (existing as Message).status, (existing as Message).subject, (existing as Message).content, (existing as Message).sender] } : undefined;
  async function save(values: string[]) { setSaving(true); setError(""); try {
    const row = channelMode ? { name: values[0], type: values[1], direction: values[2], status: values[3], notes: values[4], revision: existing ? (existing as Channel).revision : undefined } : { channelId: values[0] || null, contactId: values[1] || null, direction: values[2], status: values[3], subject: values[4], content: values[5], sender: values[6], revision: existing ? (existing as Message).revision : undefined };
    const path = channelMode ? "/api/v1/communications/channels" : "/api/v1/communications/messages";
    const response = await apiFetch(channelMode && existing ? `${path}/${existing.id}` : !channelMode && existing ? `${path}/${existing.id}` : path, { method: existing ? "PUT" : "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(row) });
    if (!response.ok) { setError(response.status === 409 ? "اطلاعات هم‌زمان تغییر کرده؛ دوباره بارگذاری کنید." : "ذخیره انجام نشد؛ نقش و ورودی‌ها را بررسی کنید."); return; }
    setEditing(null); await load();
  } catch { setError("ارتباط با سرور برقرار نشد."); } finally { setSaving(false); } }
  async function markRead(item: Message) { try { const r = await apiFetch(`/api/v1/communications/messages/${item.id}`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ channelId: item.channelId, contactId: item.contactId, direction: item.direction, status: item.status === "Unread" ? "Read" : item.status, subject: item.subject, content: item.content, sender: item.sender, revision: item.revision }) }); if (r.ok) await load(); else setError("تغییر وضعیت پیام انجام نشد."); } catch { setError("ارتباط با سرور برقرار نشد."); } }
  async function showReceipts(id: string) { setReceiptsFor(id); try { const r = await apiFetch(`/api/v1/communications/messages/${id}/receipts`); if (!r.ok) throw new Error(); setReceipts(await r.json() as Receipt[]); } catch { setError("دریافت رسیدها انجام نشد."); } }
  const title = channelMode ? "کانال‌های ارتباطی" : mode === "drafts" ? "پیش‌نویس پیام‌ها" : box === "outbox" ? "پیام‌های خروجی" : "صندوق ورودی";
  const threads = useMemo(() => {
    if (channelMode) return [];
    const groups = new Map<string, Message[]>();
    for (const message of messages) {
      const key = `${message.contactId ?? message.sender ?? message.id}:${message.channelId ?? "no-channel"}`;
      groups.set(key, [...(groups.get(key) ?? []), message]);
    }
    return [...groups.entries()].map(([id, items]) => ({
      id,
      items: [...items].sort((a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt)),
      latest: [...items].sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt))[0],
    })).sort((a, b) => Date.parse(b.latest.createdAt) - Date.parse(a.latest.createdAt));
  }, [channelMode, messages]);
  const selectedThread = threads.find((thread) => thread.id === selectedThreadId) ?? threads[0];
  return <main className="page-content"><div className="page-heading"><div><div className="eyebrow"><span/> پیام‌ها</div><h1>{title}</h1><p>{channelMode ? "کانال‌ها را ثبت و وضعیت اتصالشان را پیگیری کنید؛ هیچ ارائه‌دهنده‌ای از این صفحه فعال نمی‌شود." : "پیام‌های داخلی، پیش‌نویس پاسخ و رسیدهای ثبت‌شده را مدیریت کنید."}</p></div><div className="heading-actions"><button className="button button-secondary" onClick={() => void load()}>بازخوانی</button><button className="button button-primary" onClick={() => setEditing("new")}>{channelMode ? "افزودن کانال" : mode === "drafts" ? "پیش‌نویس جدید" : "ثبت پیام ورودی"}</button></div></div>
    <div className="notice"><div><strong>وضعیت اتصال و ارسال</strong><p>اتصال ایمیل، پیامک و پیام‌رسان بیرونی هنوز پیکربندی نشده است. رسیدهای ثبت‌شده دستی‌اند و تضمین تحویل نیستند؛ ثبت «ارسال‌شده» هیچ پیام واقعی ارسال نمی‌کند.</p></div></div>
    {error && <div className="notice" role="alert">{error}</div>}
    {!channelMode && <div className="heading-actions" style={{ margin: "16px 0" }}><button className={`button ${box === "inbox" ? "button-primary" : "button-secondary"}`} onClick={() => setBox("inbox")}>ورودی</button><button className={`button ${box === "drafts" ? "button-primary" : "button-secondary"}`} onClick={() => setBox("drafts")}>پیش‌نویس‌ها</button><button className={`button ${box === "outbox" ? "button-primary" : "button-secondary"}`} onClick={() => setBox("outbox")}>خروجی</button></div>}
    {!channelMode && mode === "inbox" && <section className="conversation-layout" aria-label="گفتگوها">
      <aside className="conversation-list"><div className="conversation-pane-heading"><div><h2>گفتگوها</h2><small>{threads.length.toLocaleString("fa-IR")} مورد</small></div><MessageCircle size={19}/></div>
        {threads.length === 0 && !loading ? <div className="empty-state">گفتگویی ثبت نشده است.</div> : threads.map((thread) => <button type="button" className={`conversation-list-item ${selectedThread?.id === thread.id ? "is-selected" : ""}`} key={thread.id} onClick={() => setSelectedThreadId(thread.id)}>
          <span className="conversation-avatar"><UserRound size={17}/></span><span className="conversation-list-copy"><strong>{thread.latest.contactName ?? thread.latest.sender ?? "مخاطب نامشخص"}</strong><small>{thread.latest.content || thread.latest.subject || "بدون متن"}</small></span><span className="conversation-list-meta"><small>{new Date(thread.latest.createdAt).toLocaleDateString("fa-IR")}</small>{thread.items.some((item) => item.status === "Unread") && <i aria-label="پیام خوانده‌نشده"/>}</span>
        </button>)}
      </aside>
      <section className="conversation-thread"><header className="conversation-thread-header"><div className="conversation-avatar"><UserRound size={19}/></div><div><strong>{selectedThread?.latest.contactName ?? selectedThread?.latest.sender ?? "گفتگو را انتخاب کنید"}</strong><small>{selectedThread?.latest.channelName ?? "کانال مشخص نشده"}</small></div><button type="button" className="icon-button" aria-label="گزینه‌های گفتگو" title="گزینه‌های گفتگو"><MoreVertical size={18}/></button></header>
        <div className="conversation-history">{loading ? <div className="empty-state">در حال دریافت پیام‌ها...</div> : !selectedThread ? <div className="empty-state">برای دیدن پیام‌ها یک گفتگو را انتخاب کنید.</div> : selectedThread.items.map((item) => <article key={item.id} className={`message-bubble ${item.direction === "Outbound" ? "message-outbound" : "message-inbound"}`}>
          <small>{item.direction === "Outbound" ? item.sender || "ارسالی" : item.contactName || item.sender || "دریافتی"}</small><p>{item.content || item.subject || "پیام بدون متن"}</p><time>{new Date(item.createdAt).toLocaleTimeString("fa-IR", { hour: "2-digit", minute: "2-digit" })}</time>
          <div className="message-bubble-actions">{item.status === "Unread" && <button type="button" onClick={() => void markRead(item)}>خوانده شد</button>}<button type="button" onClick={() => void showReceipts(item.id)}>رسید</button><button type="button" onClick={() => setEditing(item)}>ویرایش</button></div>
        </article>)}</div>
        <div className="conversation-reply-locked" role="note">پاسخ و ارسال از این صفحه غیرفعال است تا اتصال مجاز یک کانال پیکربندی شود.</div>
      </section>
      <aside className="conversation-details"><div className="conversation-details-icon"><UserRound size={24}/></div><h3>{selectedThread?.latest.contactName ?? selectedThread?.latest.sender ?? "اطلاعات مخاطب"}</h3><p>پروندهٔ گفتگو</p><dl><div><dt>کانال</dt><dd>{selectedThread?.latest.channelName ?? "ثبت نشده"}</dd></div><div><dt>شناسه مخاطب</dt><dd>{selectedThread?.latest.contactId ?? "ثبت نشده"}</dd></div><div><dt>وضعیت</dt><dd>{selectedThread ? statuses[selectedThread.latest.status] ?? selectedThread.latest.status : "—"}</dd></div><div><dt>تعداد پیام‌ها</dt><dd>{selectedThread?.items.length.toLocaleString("fa-IR") ?? "۰"}</dd></div><div><dt>آخرین پیام</dt><dd>{selectedThread ? new Date(selectedThread.latest.createdAt).toLocaleString("fa-IR") : "—"}</dd></div></dl>
      </aside>
    </section>}
    {(channelMode || mode !== "inbox") && <section className="panel table-panel"><div className="panel-header"><div><h2>{channelMode ? "فهرست کانال‌ها" : "فهرست پیام‌ها"}</h2><p>{(channelMode ? channels.length : messages.length).toLocaleString("fa-IR")} مورد</p></div></div><div className="table-wrap"><table><thead><tr>{channelMode ? <><th>کانال</th><th>نوع</th><th>جهت</th><th>وضعیت اتصال</th><th>توضیحات</th><th>عملیات</th></> : <><th>موضوع و متن</th><th>مخاطب/فرستنده</th><th>کانال</th><th>وضعیت</th><th>زمان</th><th>عملیات</th></>}</tr></thead><tbody>{channelMode ? channels.map(c => <tr key={c.id}><td>{c.name}</td><td>{types[c.type] ?? c.type}</td><td>{directions[c.direction] ?? c.direction}</td><td>{statuses[c.status] ?? c.status}</td><td>{c.notes || "—"}</td><td><button className="button button-secondary" onClick={() => setEditing(c)}>ویرایش</button></td></tr>) : messages.map(m => <tr key={m.id}><td><strong>{m.subject}</strong><br/>{m.content}</td><td>{m.contactName ?? m.sender ?? "—"}</td><td>{m.channelName ?? "—"}</td><td>{statuses[m.status] ?? m.status}</td><td>{new Date(m.createdAt).toLocaleString("fa-IR")}</td><td><div className="row-actions"><button className="button button-secondary" onClick={() => setEditing(m)}>ویرایش</button>{m.status === "Unread" && <button className="button button-secondary" onClick={() => void markRead(m)}>خوانده شد</button>}<button className="button button-secondary" onClick={() => void showReceipts(m.id)}>رسیدها</button></div></td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !channelMode && messages.length === 0 ? <div className="empty-state">پیامی ثبت نشده است.</div> : null}</div></section>}
    {editing && <RecordDialog key={editing === "new" ? `${mode}-new` : editing.id} title={editing === "new" ? channelMode ? "کانال جدید" : "پیام جدید" : `ویرایش ${channelMode ? (existing as Channel).name : (existing as Message).subject}`} fields={fields} statusOptions={[]} sample={false} saving={saving} externalError={error} fieldOptions={channelMode ? { نوع: Object.keys(types), جهت: Object.keys(directions), وضعیت: Object.keys(statuses).slice(0, 4) } : { کانال: channels.map(c => c.id), جهت: ["Inbound", "Outbound"], وضعیت: ["Unread", "Read", "Draft", "Sent", "Failed", "Closed"] }} fieldExtras={!channelMode ? { کانال: <small>کانال را انتخاب کنید؛ ID مخاطب اختیاری است. ارسال پیام بیرونی در دسترس نیست.</small>, وضعیت: <small>Sent فقط ثبت دستی است، رسید تحویل ایجاد نمی‌کند.</small> } : { نوع: <small>کانال‌های بیرونی فعال نمی‌شوند تا اتصال رسمی پیکربندی شود.</small> }} multilineFields={channelMode ? { توضیحات: 1000 } : { متن: 10000 }} optionalFields={channelMode ? ["توضیحات"] : ["کانال", "شناسه مخاطب", "فرستنده"]} record={record} onClose={() => { setEditing(null); setError(""); }} onSave={values => { if (!saving) void save(values); }} />}
    {receiptsFor && <dialog open className="record-dialog"><div className="dialog-header"><div><h2>رسیدهای ثبت‌شده</h2><p>این موارد رسید بیرونی محسوب نمی‌شوند.</p></div><button className="button button-secondary" onClick={() => setReceiptsFor(null)}>بستن</button></div><div className="table-wrap"><table><thead><tr><th>وضعیت</th><th>جزئیات</th><th>ثبت‌کننده</th><th>زمان</th></tr></thead><tbody>{receipts.map(r => <tr key={r.id}><td>{r.status}</td><td>{r.details}</td><td>{r.actorId}</td><td>{new Date(r.occurredAt).toLocaleString("fa-IR")}</td></tr>)}</tbody></table>{receipts.length === 0 && <div className="empty-state">رسیدی ثبت نشده است.</div>}</div></dialog>}
  </main>;
}
