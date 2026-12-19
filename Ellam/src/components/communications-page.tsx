"use client";
import { useCallback, useEffect, useMemo, useState, useRef } from "react";
import { ChannelManager, WhatsAppMedia } from "./channel-manager";
import css from "./channel-manager.module.css";
import { apiFetch } from "@/lib/api";
import { RecordDialog } from "@/components/record-dialog";
import { Pagination } from "./pagination";
import { MessageCircle, UserRound } from "lucide-react";

type Channel = {
  id: string;
  name: string;
  type: string;
  direction: string;
  status: string;
  notes: string;
  revision: number;
};
type Message = {
  threadKey?: string | null;
  isExternal?: boolean;
  canReply?: boolean;
  id: string;
  channelId: string | null;
  channelName: string | null;
  contactId: string | null;
  contactName: string | null;
  direction: string;
  status: string;
  subject: string;
  content: string;
  sender: string;
  createdAt: string;
  revision: number;
};
type Receipt = {
  id: string;
  kind: string;
  status: string;
  details: string;
  actorId: string;
  occurredAt: string;
};
const statuses: Record<string, string> = {
  Workflow: "گردش کار",
  Manual: "ثبت دستی",
  ManualNote: "یادداشت",
  ManuallyMarkedSent: "ثبت دستی ارسال",
  BridgeDelivery: "رسید درگاه",
  Accepted: "پذیرفته‌شده",
  Unconfirmed: "نیازمند پیگیری",
  Delivered: "تحویل‌شده",
  Undeliverable: "تحویل ناموفق",
  Disconnected: "قطع",
  Configured: "تنظیم‌شده",
  Active: "فعال",
  Disabled: "غیرفعال",
  Unread: "خوانده‌نشده",
  Read: "خوانده‌شده",
  Draft: "پیش‌نویس",
  Sending: "در حال ارسال",
  Sent: "ارسال‌شده",
  Failed: "ناموفق",
  Closed: "بسته",
};

function Reply({
  message,
  reload,
  whatsapp,
}: {
  message: Message;
  reload: () => Promise<void>;
  whatsapp: boolean;
}) {
  const isComment = message.sender?.startsWith("comment:");
  const [content, setContent] = useState("");
  const [busy, setBusy] = useState(false);
  const [requestId, setRequestId] = useState("");
  const [result, setResult] = useState("");
  const [mediaVersion, setMediaVersion] = useState(0);
  const [failure, setFailure] = useState("");
  async function send(data: FormData) {
    if (busy || !content.trim()) return;
    if (
      !window.confirm(
        isComment
          ? "این پاسخ به‌صورت دیدگاه عمومی در اینستاگرام منتشر می‌شود. ادامه می‌دهید؟"
          : "پاسخ از طریق " +
              message.channelName +
              " برای " +
              message.sender +
              " ارسال شود؟",
      )
    )
      return;
    setBusy(true);
    setResult("");
    setFailure("");
    try {
      const clientRequestId = requestId || crypto.randomUUID();
      setRequestId(clientRequestId);
      const response = await apiFetch(
        "/api/v1/communications/messages/" + message.id + "/reply",
        {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            content: content.trim(),
            clientRequestId,
            mediaType: data.get("mediaType") || null,
            mediaUrl: data.get("mediaUrl") || null,
          }),
        },
      );
      const body = await response.json().catch(() => null);
      if (!response.ok) {
        setFailure(
          body?.error ||
            body?.message ||
            "درخواست ارسال پذیرفته نشد. رسید را بررسی کنید.",
        );
        return;
      }
      setResult(
        body?.message || "پاسخ ثبت شد. وضعیت را در صندوق خروجی بررسی کنید.",
      );
      setContent("");
      setRequestId("");
      setMediaVersion((v) => v + 1);
      await reload();
    } catch {
      setFailure(
        "وضعیت ارسال مشخص نیست. پیش از تلاش مجدد صندوق خروجی را بررسی کنید.",
      );
    } finally {
      setBusy(false);
    }
  }
  return (
    <form
      className={css.reply}
      onSubmit={(e) => {
        e.preventDefault();
        void send(new FormData(e.currentTarget));
      }}
    >
      {whatsapp && (
        <fieldset disabled={busy} onChange={() => setRequestId("")}>
          <WhatsAppMedia key={mediaVersion} />
        </fieldset>
      )}
      {isComment && (
        <p className={css.error}>
          این پاسخ به‌صورت دیدگاه عمومی در اینستاگرام منتشر می‌شود.
        </p>
      )}
      <textarea
        aria-label="پاسخ"
        rows={2}
        placeholder="پاسخ به پیام…"
        disabled={busy}
        maxLength={10000}
        required
        value={content}
        onChange={(e) => {
          setContent(e.target.value);
          setRequestId("");
          setResult("");
          setFailure("");
        }}
      />
      <button
        className="button button-primary"
        disabled={busy || !content.trim()}
      >
        {busy ? "در حال ارسال…" : "ارسال پاسخ"}
      </button>
      {result && (
        <p role="status" className={css.notice}>
          {result}
        </p>
      )}
      {failure && (
        <p role="alert" className={css.error}>
          {failure}
        </p>
      )}
    </form>
  );
}

export function CommunicationsPage({
  mode,
}: {
  mode: "inbox" | "drafts" | "channels";
}) {
  return mode === "channels" ? (
    <ChannelManager />
  ) : (
    <MessageCenter mode={mode} key={mode} />
  );
}

function MessageCenter({ mode }: { mode: "inbox" | "drafts" }) {
  const [canEdit, setCanEdit] = useState(false);
  const [canNote, setCanNote] = useState(false);
  const [channels, setChannels] = useState<Channel[]>([]);
  const [messages, setMessages] = useState<Message[]>([]);
  const [editing, setEditing] = useState<Message | "new" | null>(null);
  const [error, setError] = useState("");
  const [receiptsFor, setReceiptsFor] = useState<string | null>(null);
  const [receipts, setReceipts] = useState<Receipt[]>([]);
  const [selectedThreadId, setSelectedThreadId] = useState<string | null>(null);
  const [box, setBox] = useState(mode === "drafts" ? "drafts" : "inbox");
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);

  const [page, setPage] = useState(1);
  const [total, setTotal] = useState(0);
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState("");
  const [channel, setChannel] = useState("");
  const [anchor, setAnchor] = useState("");
  const request = useRef(0);
  const receiptRequest = useRef(0);
  const [receiptLoading, setReceiptLoading] = useState(false);
  const [receiptError, setReceiptError] = useState("");
  const pageSize = 30;
  function resetView() {
    setSelectedThreadId(null);
    setPage(1);
    setAnchor("");
  }
  function changeBox(next: string, conversation = "") {
    resetView();
    setChannel("");
    setStatus("");
    setSearch("");
    setBox(next);
    setAnchor(conversation);
  }
  const load = useCallback(
    async (background = false) => {
      const id = ++request.current;
      if (!background) setLoading(true);
      try {
        const params = new URLSearchParams({
          box: anchor ? "all" : box === "inbox" ? "conversations" : box,
          page: String(page),
          pageSize: String(pageSize),
        });
        if (search.trim()) params.set("search", search.trim());
        if (status) params.set("status", status);
        if (channel) params.set("channelId", channel);
        if (anchor) params.set("conversationOf", anchor);
        const [cr, mr] = await Promise.all([
          apiFetch("/api/v1/communications/channels"),
          apiFetch("/api/v1/communications/messages?" + params),
        ]);
        if (!cr.ok || !mr.ok)
          throw Error("دریافت اطلاعات پیام‌ها و کانال‌ها ناموفق بود.");
        const c = (await cr.json()) as Channel[];
        const m = (await mr.json()) as {
          items: Message[];
          total: number;
          canEdit: boolean;
          canNote: boolean;
        };
        if (id !== request.current) return;
        if (!m.items.length && page > 1) {
          setPage(Math.max(1, Math.ceil(m.total / pageSize)));
          return;
        }
        setChannels(c);
        setCanEdit(m.canEdit);
        setCanNote(m.canNote);
        setMessages(m.items);
        setTotal(m.total);
        if (!background) setError("");
      } catch (e) {
        if (id === request.current) {
          setError(e instanceof Error ? e.message : "خطای ارتباط");
          if (!background) {
            setMessages([]);
            setTotal(0);
          }
        }
      } finally {
        if (id === request.current) setLoading(false);
      }
    },
    [search, status, channel, box, page, anchor],
  );
  useEffect(() => {
    const timer = setTimeout(() => void load(), 150);
    return () => {
      clearTimeout(timer);
      request.current++;
    };
  }, [load]);
  const fields = ["کانال", "شناسه مخاطب", "وضعیت", "موضوع", "متن", "فرستنده"];
  const existing = editing !== "new" && editing ? editing : null;
  const inbound = existing ? existing.direction === "Inbound" : box === "inbox";
  const availableStatuses = inbound
    ? ["Unread", "Read", "Closed"]
    : box === "outbox"
      ? ["Sent", "Failed", "Closed"]
      : ["Draft", "Sent", "Failed", "Closed"];
  const record = {
    id: existing?.id ?? "new",
    values: [
      existing?.channelName ?? "",
      existing?.contactId ?? "",
      statuses[existing?.status ?? availableStatuses[0]],
      existing?.subject ?? "",
      existing?.content ?? "",
      existing?.sender ?? "",
    ],
  };
  async function save(values: string[]) {
    setSaving(true);
    setError("");
    try {
      const row = {
        channelId: channels.find((c) => c.name === values[0])?.id ?? null,
        contactId: values[1] || null,
        direction: inbound ? "Inbound" : "Outbound",
        status: availableStatuses.find((v) => statuses[v] === values[2]),
        subject: values[3],
        content: values[4],
        sender: values[5],
        revision: existing?.revision,
      };
      const path = "/api/v1/communications/messages";
      const response = await apiFetch(
        existing ? `${path}/${existing.id}` : path,
        {
          method: existing ? "PUT" : "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(row),
        },
      );
      if (!response.ok) {
        setError(
          response.status === 409
            ? "اطلاعات هم‌زمان تغییر کرده؛ دوباره بارگذاری کنید."
            : "ذخیره انجام نشد؛ نقش و ورودی‌ها را بررسی کنید.",
        );
        return;
      }
      setEditing(null);
      if (
        row.direction === "Outbound" &&
        row.status !== "Draft" &&
        box === "drafts"
      )
        changeBox("outbox");
      else await load();
    } catch {
      setError("ارتباط با سرور برقرار نشد.");
    } finally {
      setSaving(false);
    }
  }
  async function markRead(item: Message, next = "Read") {
    if (
      next === "Closed" &&
      !confirm(
        "این پیام بسته شود؟ پس از بستن، پاسخ مستقیم یا ویرایش آن ممکن نیست.",
      )
    )
      return;
    try {
      const r = await apiFetch(`/api/v1/communications/messages/${item.id}`, {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          channelId: item.channelId,
          contactId: item.contactId,
          direction: item.direction,
          status: next,
          subject: item.subject,
          content: item.content,
          sender: item.sender,
          revision: item.revision,
        }),
      });
      if (r.ok) await load();
      else setError("تغییر وضعیت پیام انجام نشد.");
    } catch {
      setError("ارتباط با سرور برقرار نشد.");
    }
  }
  async function addNote(id: string, details: string) {
    if (!details.trim()) return;
    setSaving(true);
    try {
      const result = await apiFetch(
        "/api/v1/communications/messages/" + id + "/receipts",
        {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            status: "ManualNote",
            details: details.trim(),
          }),
        },
      );
      if (!result.ok) throw Error();
      await showReceipts(id);
    } catch {
      setReceiptError(
        "یادداشت ثبت نشد. پیش از تلاش مجدد رسیدها را بررسی کنید.",
      );
    } finally {
      setSaving(false);
    }
  }
  async function showReceipts(id: string) {
    const sequence = ++receiptRequest.current;
    setReceipts([]);
    setReceiptsFor(id);
    setReceiptLoading(true);
    setReceiptError("");
    try {
      const response = await apiFetch(
        "/api/v1/communications/messages/" + id + "/receipts",
      );
      if (!response.ok) throw Error();
      const items = (await response.json()) as Receipt[];
      if (sequence === receiptRequest.current) setReceipts(items);
    } catch {
      if (sequence === receiptRequest.current)
        setReceiptError("دریافت رسیدها انجام نشد.");
    } finally {
      if (sequence === receiptRequest.current) setReceiptLoading(false);
    }
  }
  const title =
    box === "drafts"
      ? "پیش‌نویس پیام‌ها"
      : box === "outbox"
        ? "پیام‌های خروجی"
        : "صندوق ورودی";
  const threads = useMemo(() => {
    const groups = new Map<string, Message[]>();
    for (const message of messages) {
      const key = `${message.threadKey ?? message.contactId ?? message.id}:${message.channelId ?? "no-channel"}`;
      groups.set(key, [...(groups.get(key) ?? []), message]);
    }
    return [...groups.entries()]
      .map(([id, items]) => ({
        id,
        items: [...items].sort(
          (a, b) => Date.parse(a.createdAt) - Date.parse(b.createdAt),
        ),
        latest: [...items].sort(
          (a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt),
        )[0],
      }))
      .sort(
        (a, b) =>
          Date.parse(b.latest.createdAt) - Date.parse(a.latest.createdAt),
      );
  }, [messages]);
  const selectedThread =
    threads.find((thread) => thread.id === selectedThreadId) ?? threads[0];
  const incoming = selectedThread?.items.findLast(
    (m) => m.direction === "Inbound",
  );
  useEffect(() => {
    if (box !== "inbox" || editing || saving || loading) return;
    const timer = setInterval(() => {
      if (!document.hidden) void load(true);
    }, 8000);
    return () => clearInterval(timer);
  }, [load, box, editing, saving, loading]);
  return (
    <main className="page-content">
      <div className="page-heading">
        <div>
          <div className="eyebrow">
            <span /> پیام‌ها
          </div>
          <h1>{title}</h1>
          <p>پیام‌های دریافتی، پیش‌نویس‌ها و رسیدهای ارسال را مدیریت کنید.</p>
        </div>
        <div className="heading-actions">
          <button
            className="button button-secondary"
            onClick={() => void load()}
          >
            بازخوانی
          </button>
          <button
            className="button button-primary"
            disabled={!canEdit || loading}
            onClick={() => setEditing("new")}
          >
            {box === "drafts"
              ? "پیش‌نویس جدید"
              : box === "inbox"
                ? "ثبت پیام ورودی"
                : "ثبت پیام خروجی"}
          </button>
        </div>
      </div>
      <div className="notice">
        <p>
          ثبت دستی پیام باعث ارسال نمی‌شود. برای ارسال واقعی، در صندوق ورودی از
          «ارسال پاسخ» استفاده کنید.
        </p>
      </div>
      {error && (
        <div className="notice" role="alert">
          {error}
        </div>
      )}
      {
        <div className="heading-actions" style={{ margin: "16px 0" }}>
          <button
            className={`button ${box === "inbox" ? "button-primary" : "button-secondary"}`}
            onClick={() => changeBox("inbox")}
          >
            ورودی
          </button>
          <button
            className={`button ${box === "drafts" ? "button-primary" : "button-secondary"}`}
            onClick={() => changeBox("drafts")}
          >
            پیش‌نویس‌ها
          </button>
          <button
            className={`button ${box === "outbox" ? "button-primary" : "button-secondary"}`}
            onClick={() => changeBox("outbox")}
          >
            خروجی
          </button>
        </div>
      }
      {anchor ? (
        <button
          className="button button-secondary mb-4"
          onClick={() => changeBox("inbox")}
        >
          بازگشت به همهٔ گفتگوها
        </button>
      ) : (
        <div className="grid gap-3 md:grid-cols-3 mb-4">
          <label className="form-field">
            جستجوی پیام
            <input
              type="search"
              maxLength={160}
              placeholder="عنوان، متن، مخاطب یا فرستنده"
              value={search}
              onChange={(e) => {
                resetView();
                setSearch(e.target.value);
              }}
            />
          </label>
          <label className="form-field">
            کانال
            <select
              value={channel}
              onChange={(e) => {
                resetView();
                setChannel(e.target.value);
              }}
            >
              <option value="">همهٔ کانال‌ها</option>
              {channels.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </select>
          </label>
          {box !== "drafts" && (
            <label className="form-field">
              وضعیت پیام
              <select
                value={status}
                onChange={(e) => {
                  resetView();
                  setStatus(e.target.value);
                }}
              >
                <option value="">همهٔ وضعیت‌ها</option>
                {[
                  ...(box === "inbox" ? ["Unread", "Read"] : []),
                  "Sent",
                  "Failed",
                  "Closed",
                  "Sending",
                  "Delivered",
                  "Undeliverable",
                  "Unconfirmed",
                ].map((k) => (
                  <option key={k} value={k}>
                    {statuses[k]}
                  </option>
                ))}
              </select>
            </label>
          )}
        </div>
      )}
      <Pagination
        page={page}
        total={total}
        pageSize={pageSize}
        onPageChange={(p) => {
          setPage(p);
          setSelectedThreadId(null);
        }}
      />
      {box === "inbox" && (
        <section className="conversation-layout" aria-label="گفتگوها">
          <aside className="conversation-list">
            <div className="conversation-pane-heading">
              <div>
                <h2>گفتگوها</h2>
                <small>{threads.length.toLocaleString("fa-IR")} مورد</small>
              </div>
              <MessageCircle size={19} />
            </div>
            {threads.length === 0 && !loading ? (
              <div className="empty-state">گفتگویی ثبت نشده است.</div>
            ) : (
              threads.map((thread) => (
                <button
                  type="button"
                  className={`conversation-list-item ${selectedThread?.id === thread.id ? "is-selected" : ""}`}
                  key={thread.id}
                  onClick={() => setSelectedThreadId(thread.id)}
                >
                  <span className="conversation-avatar">
                    <UserRound size={17} />
                  </span>
                  <span className="conversation-list-copy">
                    <strong>
                      {thread.latest.contactName ??
                        thread.latest.sender ??
                        "مخاطب نامشخص"}
                    </strong>
                    <small>
                      {thread.latest.content ||
                        thread.latest.subject ||
                        "بدون متن"}
                    </small>
                  </span>
                  <span className="conversation-list-meta">
                    <small>
                      {new Date(thread.latest.createdAt).toLocaleDateString(
                        "fa-IR",
                      )}
                    </small>
                    {thread.items.some((item) => item.status === "Unread") && (
                      <i aria-label="پیام خوانده‌نشده" />
                    )}
                  </span>
                </button>
              ))
            )}
          </aside>
          <section className="conversation-thread">
            <header className="conversation-thread-header">
              <div className="conversation-avatar">
                <UserRound size={19} />
              </div>
              <div>
                <strong>
                  {selectedThread?.latest.contactName ??
                    selectedThread?.latest.sender ??
                    "گفتگو را انتخاب کنید"}
                </strong>
                <small>
                  {selectedThread?.latest.channelName ?? "کانال مشخص نشده"}
                </small>
              </div>
              {!anchor && selectedThread && (
                <button
                  className="button button-secondary"
                  onClick={() => changeBox("inbox", selectedThread.latest.id)}
                >
                  سابقهٔ گفتگو
                </button>
              )}
            </header>
            <div className="conversation-history">
              {loading ? (
                <div className="empty-state">در حال دریافت پیام‌ها...</div>
              ) : !selectedThread ? (
                <div className="empty-state">
                  برای دیدن پیام‌ها یک گفتگو را انتخاب کنید.
                </div>
              ) : (
                selectedThread.items.map((item) => (
                  <article
                    key={item.id}
                    className={`message-bubble ${item.direction === "Outbound" ? "message-outbound" : "message-inbound"}`}
                  >
                    <small>
                      {item.direction === "Outbound"
                        ? "پاسخ کارشناس"
                        : item.contactName || item.sender || "دریافتی"}
                    </small>
                    <p>{item.content || item.subject || "پیام بدون متن"}</p>
                    <time>
                      {new Date(item.createdAt).toLocaleTimeString("fa-IR", {
                        hour: "2-digit",
                        minute: "2-digit",
                      })}
                    </time>
                    <div className="message-bubble-actions">
                      <span>{statuses[item.status] ?? item.status}</span>
                      {canEdit &&
                        item.direction === "Inbound" &&
                        item.status !== "Closed" && (
                          <button
                            type="button"
                            onClick={() => void markRead(item, "Closed")}
                          >
                            بستن پیام
                          </button>
                        )}
                      {canEdit && item.status === "Read" && (
                        <button
                          type="button"
                          onClick={() => void markRead(item, "Unread")}
                        >
                          خوانده‌نشده
                        </button>
                      )}
                      {canEdit && item.status === "Unread" && (
                        <button
                          type="button"
                          onClick={() => void markRead(item)}
                        >
                          خوانده شد
                        </button>
                      )}
                      <button
                        type="button"
                        onClick={() => void showReceipts(item.id)}
                      >
                        رسید
                      </button>
                      {canEdit &&
                        !item.isExternal &&
                        !["Sent", "Closed", "Sending"].includes(
                          item.status,
                        ) && (
                          <button
                            type="button"
                            onClick={() => setEditing(item)}
                          >
                            ویرایش
                          </button>
                        )}
                    </div>
                  </article>
                ))
              )}
            </div>
            {canEdit && !loading && box === "inbox" && incoming?.canReply ? (
              <Reply
                key={incoming.id}
                message={incoming}
                reload={load}
                whatsapp={channels.some(
                  (c) => c.id === incoming.channelId && c.type === "WhatsApp",
                )}
              />
            ) : (
              <div className="conversation-reply-locked" role="note">
                پاسخ مستقیم فقط برای پیام ورودی قابل پاسخ در کانال فعال در دسترس
                است.
              </div>
            )}
          </section>
          <aside className="conversation-details">
            <div className="conversation-details-icon">
              <UserRound size={24} />
            </div>
            <h3>
              {selectedThread?.latest.contactName ??
                selectedThread?.latest.sender ??
                "اطلاعات مخاطب"}
            </h3>
            <p>پروندهٔ گفتگو</p>
            <dl>
              <div>
                <dt>کانال</dt>
                <dd>{selectedThread?.latest.channelName ?? "ثبت نشده"}</dd>
              </div>
              <div>
                <dt>شناسه مخاطب</dt>
                <dd>{selectedThread?.latest.contactId ?? "ثبت نشده"}</dd>
              </div>
              <div>
                <dt>وضعیت</dt>
                <dd>
                  {selectedThread
                    ? (statuses[selectedThread.latest.status] ??
                      selectedThread.latest.status)
                    : "—"}
                </dd>
              </div>
              <div>
                <dt>تعداد پیام‌ها</dt>
                <dd>
                  {selectedThread?.items.length.toLocaleString("fa-IR") ?? "۰"}
                </dd>
              </div>
              <div>
                <dt>آخرین پیام</dt>
                <dd>
                  {selectedThread
                    ? new Date(selectedThread.latest.createdAt).toLocaleString(
                        "fa-IR",
                      )
                    : "—"}
                </dd>
              </div>
            </dl>
          </aside>
        </section>
      )}
      {box !== "inbox" && (
        <section className="panel table-panel">
          <div className="panel-header">
            <div>
              <h2>فهرست پیام‌ها</h2>
              <p>{total.toLocaleString("fa-IR")} مورد</p>
            </div>
          </div>
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>موضوع و متن</th>
                  <th>مخاطب/فرستنده</th>
                  <th>کانال</th>
                  <th>وضعیت</th>
                  <th>زمان</th>
                  <th>عملیات</th>
                </tr>
              </thead>
              <tbody>
                {messages.map((m) => (
                  <tr key={m.id}>
                    <td>
                      <strong>{m.subject}</strong>
                      <br />
                      {m.content}
                    </td>
                    <td>{m.contactName ?? m.sender ?? "—"}</td>
                    <td>{m.channelName ?? "—"}</td>
                    <td>
                      {statuses[m.status] ?? m.status}
                      {!m.isExternal && (
                        <small className="block">ثبت دستی</small>
                      )}
                    </td>
                    <td>{new Date(m.createdAt).toLocaleString("fa-IR")}</td>
                    <td>
                      <div className="row-actions">
                        {canEdit &&
                          !m.isExternal &&
                          !["Sent", "Closed"].includes(m.status) && (
                            <button
                              className="button button-secondary"
                              onClick={() => setEditing(m)}
                            >
                              ویرایش
                            </button>
                          )}
                        {m.status === "Unread" && (
                          <button
                            className="button button-secondary"
                            onClick={() => void markRead(m)}
                          >
                            خوانده شد
                          </button>
                        )}
                        <button
                          className="button button-secondary"
                          onClick={() => void showReceipts(m.id)}
                        >
                          رسیدها
                        </button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
            {loading ? (
              <div className="empty-state">در حال دریافت...</div>
            ) : messages.length === 0 ? (
              <div className="empty-state">پیامی ثبت نشده است.</div>
            ) : null}
          </div>
        </section>
      )}
      {editing && (
        <RecordDialog
          key={editing === "new" ? `${mode}-new` : editing.id}
          title={editing === "new" ? "پیام جدید" : `ویرایش ${editing.subject}`}
          fields={fields}
          statusOptions={[]}
          sample={false}
          saving={saving}
          externalError={error}
          requiredFields={["موضوع", "متن"]}
          fieldOptions={{
            کانال: channels
              .filter(
                (c) =>
                  c.direction === "Both" ||
                  c.direction === (inbound ? "Inbound" : "Outbound"),
              )
              .map((c) => c.name),
            وضعیت: availableStatuses.map((k) => statuses[k]),
          }}
          description="این فرم فقط ثبت دستی است و هیچ پیامی ارسال نمی‌کند."
          multilineFields={{ متن: 10000 }}
          optionalFields={["کانال", "شناسه مخاطب", "فرستنده"]}
          record={record}
          onClose={() => {
            setEditing(null);
            setError("");
          }}
          onSave={(values) => {
            if (!saving) void save(values);
          }}
        />
      )}
      {receiptsFor && (
        <dialog open className="record-dialog">
          <div className="dialog-header">
            <div>
              <h2>رسیدهای ثبت‌شده</h2>
              <p>نوع رسید را بررسی کنید. ثبت دستی به معنی تحویل نیست.</p>
            </div>
            <button
              className="button button-secondary"
              disabled={saving}
              onClick={() => setReceiptsFor(null)}
            >
              بستن
            </button>
          </div>
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>نوع</th>
                  <th>وضعیت</th>
                  <th>جزئیات</th>
                  <th>ثبت‌کننده</th>
                  <th>زمان</th>
                </tr>
              </thead>
              <tbody>
                {receipts.map((r) => (
                  <tr key={r.id}>
                    <td>{statuses[r.kind] ?? r.kind}</td>
                    <td>{statuses[r.status] ?? r.status}</td>
                    <td>{r.details}</td>
                    <td>{r.actorId}</td>
                    <td>{new Date(r.occurredAt).toLocaleString("fa-IR")}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            {canNote &&
              messages.some((m) => m.id === receiptsFor && !m.isExternal) &&
              !receiptLoading && (
                <form
                  className="p-3"
                  onSubmit={(event) => {
                    event.preventDefault();
                    if (!saving)
                      void addNote(
                        receiptsFor,
                        String(
                          new FormData(event.currentTarget).get("details") ??
                            "",
                        ),
                      );
                  }}
                >
                  <label className="form-field">
                    یادداشت پیگیری
                    <textarea
                      name="details"
                      required
                      maxLength={1000}
                      disabled={saving}
                    />
                  </label>
                  <button className="button button-secondary" disabled={saving}>
                    ثبت یادداشت
                  </button>
                </form>
              )}
            {receiptError && <p role="alert">{receiptError}</p>}
            {receiptLoading && <p>در حال دریافت رسیدها…</p>}
            {!receiptError && !receiptLoading && receipts.length === 0 && (
              <div className="empty-state">رسیدی ثبت نشده است.</div>
            )}
          </div>
        </dialog>
      )}
    </main>
  );
}
