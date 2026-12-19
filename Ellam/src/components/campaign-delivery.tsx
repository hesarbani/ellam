"use client";
import { useEffect, useState, useRef } from "react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "./pagination";
import { CirclePause, Play, RefreshCw, Search, X } from "lucide-react";

type Choice = {
  id: string;
  name: string;
  organization?: string;
  eligible: boolean;
  reason: string;
};
type Channel = {
  id: string;
  name: string;
  unitCost: number;
  currencyCode: string;
};
type Page<T> = { items: T[]; total: number };
type Audience = Page<Choice> & {
  maxRecipients: number;
  enabled: boolean;
  timeZoneId: string;
  reviewed: boolean;
  channels: Channel[];
};
type Delivery = Page<{
  id: string;
  campaignRevision: number;
  contactName: string;
  scheduledAt?: string;
  submittedAt?: string;
  status: string;
  errorCode?: string;
}> & {
  phase: string;
  revision: number;
  hasQueued: boolean;
  hasPaused: boolean;
  counts: { status: string; count: number }[];
};
type Draft = {
  maskedPhone: string;
  currencyCode: string;
  id: string;
  channel: string;
  contactName: string;
  status: string;
  revision: number;
  estimatedCost: number;
  createdAt: string;
  expiresAt?: string;
  canSend: boolean;
};
type Campaign = {
  providerMode?: string;
  id: string;
  revision: number;
  messageContent: string;
  purpose: string;
  audience: string;
  status: string;
  budget: number | null;
  startsOn: string | null;
  endsOn: string | null;
};
const labels: Record<string, string> = {
  Scheduled: "زمان‌بندی شده",
  Running: "در حال اجرا یا آمادهٔ پردازش",
  Review: "در انتظار بازبینی",
  Reviewed: "محتوا بازبینی شده",
  Completed: "پایان‌یافته",
  Partial: "پایان با نتایج متفاوت",
  Queued: "در صف",
  Paused: "متوقف",
  Cancelled: "لغوشده",
  SandboxAccepted: "پذیرش آزمایشی",
  Blocked: "مسدود",
  NeedsReview: "نیازمند بررسی",
  Draft: "پیش‌نویس",
  Sent: "ارسال‌شده",
  Sending: "در حال ارسال",
  Delivered: "تحویل‌شده",
  Failed: "ناموفق",
  Expired: "منقضی",
  Unknown: "نامشخص",
  Closed: "بسته",
  Undeliverable: "تحویل ناموفق",
  Unconfirmed: "تأییدنشده",
  Accepted: "پذیرش درگاه",
};
const reasons: Record<string, string> = {
  OUTSIDE_WINDOW: "خارج از بازهٔ زمانی کمپین",
  SANDBOX_DISABLED: "اجرای آزمایشی غیرفعال است",
  OUTSIDE_SEGMENT: "مخاطب خارج از گروه هدف است",
  CONSENT_BLOCKED: "منع تماس یا نبود رضایت معتبر",
  PRODUCT_CHANGED: "تغییر محصول",
  CAMPAIGN_REVISION: "تغییر نسخهٔ کمپین",
  UNKNOWN_OUTCOME: "نتیجه نامعلوم",
  SANDBOX_REJECTED: "رد آزمون",
  SANDBOX_TEMPORARY: "خطای موقت",
  SEGMENT_CHANGED: "تغییر گروه",
  CAMPAIGN_EXPIRED: "پایان بازهٔ کمپین",
};
const stamp = (v?: string) =>
  v
    ? new Date(v).toLocaleString("fa-IR", {
        dateStyle: "short",
        timeStyle: "short",
      })
    : "—";
const num = (n: number) => n.toLocaleString("fa-IR");
const primary = "button button-primary",
  secondary = "button button-secondary";

function useData<T>(
  path: string,
  refresh: number,
): { data?: T; error?: string } {
  const [result, set] = useState<{ key: string; data?: T; error?: string }>();
  const key = path + "#" + refresh;
  useEffect(() => {
    if (!path) return;
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      try {
        const response = await apiFetch(path, { signal: controller.signal });
        const data = await response.json().catch(() => null);
        if (!response.ok || !data)
          throw Error(
            response.status === 403
              ? "نقش شما مجوز مشاهدهٔ این بخش را ندارد."
              : (data?.error ?? "دریافت اطلاعات انجام نشد."),
          );
        if (!controller.signal.aborted) set({ key, data });
      } catch (e) {
        if (!controller.signal.aborted)
          set({
            key,
            error:
              e instanceof Error && !(e instanceof TypeError)
                ? e.message
                : "ارتباط با سرور برقرار نشد.",
          });
      }
    }, 200);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [path, key]);
  return result?.key === key ? result : {};
}
function State({ error }: { error?: string }) {
  return error ? (
    <p className="form-error" role="alert">
      {error}
    </p>
  ) : (
    <p className="py-2" role="status">
      در حال دریافت…
    </p>
  );
}

export function CampaignDelivery({
  campaign: c,
  onReview,
}: {
  campaign: Campaign;
  onReview: () => void;
}) {
  const base = "/api/v1/campaigns/" + c.id + "/";
  const [tab, open] = useState<"audience" | "delivery" | "drafts">(
    c.status === "Review" ? "audience" : "delivery",
  );
  const [refresh, reload] = useState(0);
  const [search, query] = useState(""),
    [page, setPage] = useState(1);
  const [status, filter] = useState(""),
    [reportPage, setReportPage] = useState(1),
    [draftPage, setDraftPage] = useState(1);
  const [selected, select] = useState<Record<string, string>>({});
  const [when, schedule] = useState(""),
    [channelId, pickChannel] = useState("");
  const [busy, lock] = useState(false),
    [error, fail] = useState(""),
    [notice, tell] = useState("");
  const who = useData<{ roles: string[] }>("/api/v1/auth/me", 0);
  const admin = who.data?.roles.some((role) =>
    ["Owner", "Admin"].includes(role),
  );
  const audience = useData<Audience>(
    admin && tab === "audience"
      ? base +
          "audience?page=" +
          page +
          "&search=" +
          encodeURIComponent(search.trim())
      : "",
    refresh,
  );
  const delivery = useData<Delivery>(
    tab === "delivery"
      ? base +
          "delivery-status?page=" +
          reportPage +
          "&pageSize=20&status=" +
          encodeURIComponent(status)
      : "",
    refresh,
  );
  const drafts = useData<
    Page<Draft> & {
      paused: boolean;
      workspacePaused: boolean;
      currencyCode: string;
      costs: { currencyCode: string; held: number; submitted: number }[];
    }
  >(
    tab === "drafts" && admin ? base + "sms-drafts?page=" + draftPage : "",
    refresh,
  );
  const a = audience.data,
    d = delivery.data;
  const channel = a?.channels.find((x) => x.id === channelId);
  const contactIds = Object.keys(selected);
  const count = contactIds.length;
  const invalid =
    !a?.reviewed ||
    count === 0 ||
    count > a.maxRecipients ||
    a.items.some((x) => x.id in selected && !x.eligible);
  function changeTab(value: typeof tab) {
    open(value);
    fail("");
    tell("");
  }
  function toggle(item: Choice) {
    select((prev) => {
      const next = { ...prev };
      if (item.id in next) delete next[item.id];
      else next[item.id] = item.name;
      return next;
    });
  }
  async function post(action: string, body: object) {
    if (busy) return;
    lock(true);
    fail("");
    tell("");
    try {
      const response = await apiFetch(base + action, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ revision: c.revision, ...body }),
      });
      const data = await response.json().catch(() => null);
      if (!response.ok) {
        fail(
          data?.error ??
            (response.status === 403
              ? "نقش شما مجوز این عملیات را ندارد."
              : "عملیات انجام نشد. وضعیت و نسخهٔ کمپین را بررسی کنید."),
        );
        return;
      }
      if (action === "sandbox-send") {
        tell(
          "در صف آزمایشی " +
            num(data.queued) +
            " · تکراری " +
            num(data.skippedAsDuplicate) +
            " · مسدود " +
            num(data.blocked) +
            (data.scheduledAt ? " · زمان " + stamp(data.scheduledAt) : ""),
        );
        select({});
        schedule("");
        filter("");
        setReportPage(1);
        open("delivery");
      } else if (action === "sandbox-control")
        tell("وضعیت " + num(data.changed) + " گیرنده تغییر کرد.");
      else if (action === "sms-control")
        tell(
          data.paused
            ? "پیامک این نسخه متوقف شد."
            : "توقف پیامک این نسخه برداشته شد.",
        );
      else if (action === "prepare-sms") {
        tell(
          "پیش‌نویس " +
            num(data.prepared) +
            " · ردشده " +
            num(data.skipped) +
            " · هزینهٔ برآوردی " +
            num(data.estimatedCost) +
            " " +
            channel?.currencyCode,
        );
        select({});
        setDraftPage(1);
        open("drafts");
      } else
        tell(
          action.endsWith("cancel")
            ? "پیش‌نویس لغو شد."
            : "درخواست ثبت شد. وضعیت و رسید درگاه را بررسی کنید.",
        );
    } catch {
      fail("پاسخ قطعی دریافت نشد. قبل از تلاش دوباره وضعیت را به‌روز کنید.");
    } finally {
      lock(false);
      reload((x) => x + 1);
    }
  }
  function enqueue() {
    const time = when ? new Date(when) : null;
    if (
      time &&
      (!Number.isFinite(time.valueOf()) || time.valueOf() <= Date.now())
    ) {
      fail("برای زمان‌بندی، زمان آینده را وارد کنید.");
      return;
    }
    void post("sandbox-send", {
      contactIds,
      confirmation: "SANDBOX_ONLY",
      scheduledAt: time?.toISOString(),
    });
  }
  function control(action: string) {
    if (
      action === "cancel" &&
      !confirm("تمام آزمون‌های در صف و متوقف همین نسخه لغو شوند؟")
    )
      return;
    void post("sandbox-control", { action });
  }
  const [sendTarget, confirmSend] = useState<Draft | null>(null);
  const olderPending = [
    ...new Set(
      d?.items
        .filter(
          (x) =>
            x.campaignRevision !== c.revision &&
            ["Queued", "Paused"].includes(x.status),
        )
        .map((x) => x.campaignRevision),
    ),
  ];
  const hasQueued = d?.revision === c.revision && d.hasQueued;
  const hasPaused = d?.revision === c.revision && d.hasPaused;
  return (
    <section className="panel my-5 p-5 space-y-4" aria-label="اجرای کمپین">
      {sendTarget && (
        <ConfirmMessage
          row={sendTarget}
          text={c.messageContent}
          close={() => confirmSend(null)}
          send={() => {
            confirmSend(null);
            void post("sms-drafts/" + sendTarget.id + "/confirm", {
              confirmation: "SEND_SMS",
            });
          }}
        />
      )}
      <div className="flex flex-wrap gap-3 justify-between items-center">
        <div>
          <h2 className="font-bold">اجرای کمپین · نسخهٔ {num(c.revision)}</h2>
          <p className="text-sm text-slate-600 mt-1">
            {c.audience} · هدف مجوز {c.purpose || "—"} · بودجه{" "}
            {c.budget?.toLocaleString("fa-IR") ?? "—"}
          </p>
        </div>
        <button
          className={secondary}
          disabled={busy}
          onClick={() => reload((v) => v + 1)}
        >
          <RefreshCw size={15} />
          به‌روزرسانی
        </button>
      </div>
      <blockquote
        className="rounded-lg bg-slate-50 p-4 whitespace-pre-wrap break-words max-h-52 overflow-auto"
        dir="auto"
      >
        {c.messageContent || "متن پیام وارد نشده است."}
      </blockquote>
      <div className="flex flex-wrap gap-2">
        {c.status === "Review" && (
          <button
            disabled={busy}
            aria-pressed={tab === "audience"}
            className={tab === "audience" ? primary : secondary}
            onClick={() => changeTab("audience")}
          >
            انتخاب مخاطب
          </button>
        )}
        <button
          disabled={busy}
          aria-pressed={tab === "delivery"}
          className={tab === "delivery" ? primary : secondary}
          onClick={() => changeTab("delivery")}
        >
          گزارش آزمون
        </button>
        {admin && (
          <button
            disabled={busy}
            aria-pressed={tab === "drafts"}
            className={tab === "drafts" ? primary : secondary}
            onClick={() => changeTab("drafts")}
          >
            پیش‌نویس و وضعیت پیامک واقعی
          </button>
        )}
      </div>
      {notice && (
        <p role="status" className="notice">
          {notice}
        </p>
      )}
      {error && (
        <p role="alert" className="form-error">
          {error}
        </p>
      )}
      <fieldset disabled={busy} className="min-w-0 space-y-4">
        {tab === "audience" &&
          (!who.data ? (
            <State error={who.error} />
          ) : !admin ? (
            <p>انتخاب مخاطبان و اجرای کمپین در اختیار مدیر یا مالک است.</p>
          ) : (
            <>
              <div className="flex flex-wrap items-center justify-between gap-3">
                <label className="search-box">
                  <Search size={16} />
                  <input
                    aria-label="جستجوی مخاطب"
                    placeholder="جستجوی مخاطب"
                    maxLength={100}
                    value={search}
                    onChange={(e) => {
                      query(e.target.value);
                      setPage(1);
                    }}
                  />
                </label>
                <span>
                  انتخاب‌شده {num(count)} {a && "از " + num(a.maxRecipients)}
                </span>
                {count > 0 && (
                  <button className={secondary} onClick={() => select({})}>
                    پاک کردن انتخاب‌ها
                  </button>
                )}
              </div>
              {count > 0 && (
                <div className="flex flex-wrap gap-2">
                  {Object.entries(selected).map(([id, name]) => (
                    <button
                      key={id}
                      className="inline-flex items-center gap-1 px-2 py-1 bg-indigo-50 text-indigo-800 rounded-lg"
                      aria-label={"حذف " + name + " از انتخاب"}
                      onClick={() =>
                        select((prev) => {
                          const next = { ...prev };
                          delete next[id];
                          return next;
                        })
                      }
                    >
                      {name}
                      <X size={14} />
                    </button>
                  ))}
                </div>
              )}
              {!a ? (
                <State error={audience.error} />
              ) : (
                <>
                  {!a.reviewed && (
                    <div className="notice">
                      <p>
                        اجرای این نسخه به بررسی معتبر محتوا نیاز دارد. اگر قبلاً
                        تأیید شده، گروه مخاطب، محصول، بودجه و تنظیمات کمپین را
                        دوباره بررسی کنید.
                      </p>
                      <button className={secondary} onClick={onReview}>
                        بررسی محتوا
                      </button>
                    </div>
                  )}
                  {a.items.length > 0 ? (
                    <>
                      <button
                        className={secondary}
                        disabled={
                          count >= a.maxRecipients ||
                          !a.items.some(
                            (x) => x.eligible && !(x.id in selected),
                          )
                        }
                        onClick={() => {
                          const next = { ...selected };
                          for (const item of a.items)
                            if (
                              item.eligible &&
                              Object.keys(next).length < a.maxRecipients
                            )
                              next[item.id] = item.name;
                          select(next);
                        }}
                      >
                        انتخاب مجازهای این صفحه تا سقف
                      </button>
                      <div className="grid gap-2 sm:grid-cols-2">
                        {a.items.map((item) => (
                          <label
                            key={item.id}
                            className={
                              "rounded-xl border px-3 py-2 flex items-center gap-3 " +
                              (item.id in selected
                                ? "border-indigo-400 bg-indigo-50"
                                : "border-slate-200")
                            }
                          >
                            <input
                              type="checkbox"
                              className="size-4 accent-indigo-600"
                              checked={item.id in selected}
                              disabled={
                                !(item.id in selected) &&
                                (!item.eligible || count >= a.maxRecipients)
                              }
                              onChange={() => toggle(item)}
                            />
                            <span className="min-w-0 break-words">
                              <strong>{item.name}</strong>{" "}
                              {item.organization && " · " + item.organization}
                              <small
                                className={
                                  "block " +
                                  (item.eligible
                                    ? "text-emerald-700"
                                    : "text-amber-800")
                                }
                              >
                                {item.reason ||
                                  (item.eligible ? "مجاز" : "غیرمجاز")}
                              </small>
                            </span>
                          </label>
                        ))}
                      </div>
                    </>
                  ) : (
                    <p>مخاطبی پیدا نشد.</p>
                  )}
                  <Pagination
                    page={page}
                    pageSize={20}
                    total={a.total}
                    onPageChange={setPage}
                  />
                  <div className="grid gap-3 md:grid-cols-2">
                    <div className="border border-indigo-100 bg-indigo-50/50 rounded-xl p-4 space-y-3">
                      <strong>اجرای آزمایشی</strong>
                      <p>
                        هیچ پیامکی ارسال نمی‌شود. برای اجرای فوری، زمان را خالی
                        بگذارید.
                      </p>
                      {a.enabled ? (
                        <>
                          <label className="form-field">
                            زمان آزمون به وقت دستگاه (
                            {Intl.DateTimeFormat().resolvedOptions().timeZone})
                            <input
                              type="datetime-local"
                              value={when}
                              dir="ltr"
                              onChange={(e) => schedule(e.target.value)}
                            />
                          </label>
                          <small className="block">
                            بازهٔ کمپین {c.startsOn} تا {c.endsOn} ·{" "}
                            {a.timeZoneId}
                          </small>
                          <button
                            className={primary}
                            disabled={invalid}
                            onClick={enqueue}
                          >
                            {when ? "زمان‌بندی آزمون" : "صف‌بندی آزمایشی"}
                          </button>
                        </>
                      ) : (
                        <p>اجرای آزمایشی در تنظیمات غیرفعال است.</p>
                      )}
                    </div>
                    <div className="border border-slate-200 rounded-xl p-4 space-y-3">
                      <strong>آماده‌سازی پیامک واقعی</strong>
                      <p>
                        در این مرحله فقط پیش‌نویس ساخته می‌شود. ارسال هر پیام
                        تأیید جداگانه می‌خواهد.
                      </p>
                      {a.channels.length ? (
                        <>
                          <label className="form-field">
                            درگاه پیامک
                            <select
                              value={channelId}
                              onChange={(e) => pickChannel(e.target.value)}
                            >
                              <option value="">انتخاب درگاه</option>
                              {a.channels.map((x) => (
                                <option key={x.id} value={x.id}>
                                  {x.name} · {num(x.unitCost)} {x.currencyCode}
                                </option>
                              ))}
                            </select>
                          </label>
                          {channel && (
                            <p>
                              برآورد برای {num(count)} انتخاب پیش از پالایش
                              نهایی · {num(channel.unitCost * count)}{" "}
                              {channel.currencyCode}
                            </p>
                          )}
                          <button
                            className={secondary}
                            disabled={invalid || !channel}
                            onClick={() =>
                              void post("prepare-sms", {
                                contactIds,
                                channelId,
                              })
                            }
                          >
                            ساخت پیش‌نویس برای انتخاب‌ها
                          </button>
                        </>
                      ) : (
                        <p className="text-sm text-slate-600">
                          {c.providerMode === "manual-sms"
                            ? "درگاه فعال و پیکربندی‌شده برای پیامک کمپین در دسترس نیست. از مدیر بخواهید مجوز درگاه، تعرفه، ارز و تنظیمات رسید را بررسی کند."
                            : "آماده‌سازی پیامک در این نسخه فعال نشده است. برای فعال‌سازی، کمپین را به پیش‌نویس بازگردانید، گزینهٔ پیامک واقعی را انتخاب کنید و نسخهٔ جدید را به بررسی بفرستید."}
                        </p>
                      )}
                    </div>
                  </div>
                </>
              )}
            </>
          ))}
        {tab === "delivery" && (
          <>
            <div className="flex flex-wrap gap-2">
              <button
                aria-pressed={!status}
                className={!status ? primary : secondary}
                onClick={() => {
                  filter("");
                  setReportPage(1);
                }}
              >
                همه
              </button>
              {[
                "Queued",
                "Paused",
                "Cancelled",
                "SandboxAccepted",
                "Blocked",
                "NeedsReview",
              ].map((key) => (
                <button
                  key={key}
                  aria-pressed={status === key}
                  className={status === key ? primary : secondary}
                  onClick={() => {
                    filter(key);
                    setReportPage(1);
                  }}
                >
                  {labels[key]}{" "}
                  {d && num(d.counts.find((x) => x.status === key)?.count ?? 0)}
                </button>
              ))}
            </div>
            {d && (
              <strong>
                وضعیت آزمون نسخهٔ {num(d.revision)} ·{" "}
                {labels[d.phase] ?? d.phase}
              </strong>
            )}
            <p>
              شمارنده‌ها همهٔ نسخه‌ها را پوشش می‌دهند. پذیرش آزمایشی به معنی
              تحویل پیام به گیرنده نیست.
            </p>
            {!d ? (
              <State error={delivery.error} />
            ) : (
              <>
                {admin && c.status === "Review" && (hasPaused || hasQueued) && (
                  <div className="flex flex-wrap items-center gap-2">
                    <strong>
                      همهٔ آزمون‌های در انتظار نسخهٔ {num(c.revision)}
                    </strong>
                    {hasQueued && (
                      <button
                        className={secondary}
                        onClick={() => control("pause")}
                      >
                        <CirclePause size={15} />
                        توقف
                      </button>
                    )}
                    {hasPaused && (
                      <button
                        className={secondary}
                        onClick={() => control("resume")}
                      >
                        <Play size={15} />
                        ادامه
                      </button>
                    )}
                    <button
                      className={secondary}
                      onClick={() => control("cancel")}
                    >
                      لغو آزمون‌ها
                    </button>
                  </div>
                )}
                {admin &&
                  olderPending.map((revision) => (
                    <button
                      key={revision}
                      className={secondary}
                      onClick={() => {
                        if (
                          confirm(
                            "تمام آزمون‌های در انتظار نسخهٔ قدیمی " +
                              num(revision) +
                              " لغو شوند؟",
                          )
                        )
                          void post("sandbox-control", {
                            revision,
                            action: "cancel",
                          });
                      }}
                    >
                      لغو آزمون‌های نسخهٔ قدیمی {num(revision)}
                    </button>
                  ))}
                {d.items.length ? (
                  <div className="table-wrap">
                    <table>
                      <thead>
                        <tr>
                          <th>مخاطب</th>
                          <th>نسخه</th>
                          <th>زمان برنامه</th>
                          <th>پذیرش</th>
                          <th>وضعیت</th>
                        </tr>
                      </thead>
                      <tbody>
                        {d.items.map((x) => (
                          <tr key={x.id}>
                            <td>{x.contactName || "—"}</td>
                            <td>{num(x.campaignRevision)}</td>
                            <td>{stamp(x.scheduledAt)}</td>
                            <td>{stamp(x.submittedAt)}</td>
                            <td>
                              {labels[x.status] ?? x.status}
                              {x.errorCode && (
                                <small className="block">
                                  {reasons[x.errorCode] ?? x.errorCode}
                                </small>
                              )}
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                ) : (
                  <p>نتیجه‌ای برای نمایش وجود ندارد.</p>
                )}
                <Pagination
                  page={reportPage}
                  pageSize={20}
                  total={d.total}
                  onPageChange={setReportPage}
                />
              </>
            )}
          </>
        )}
        {tab === "drafts" &&
          (!drafts.data ? (
            <State error={drafts.error} />
          ) : (
            <>
              {c.providerMode === "manual-sms" && c.status === "Review" && (
                <div className="flex flex-wrap gap-3 items-center">
                  {drafts.data.workspacePaused && (
                    <strong>پیامک کمپین‌ها در فضای کاری متوقف است.</strong>
                  )}
                  <button
                    className={secondary}
                    disabled={busy}
                    onClick={() =>
                      void post("sms-control", {
                        action: drafts.data?.paused ? "resume" : "pause",
                      })
                    }
                  >
                    {drafts.data.paused
                      ? "رفع توقف پیامک این نسخه"
                      : "توقف پیامک این نسخه"}
                  </button>
                  <span>
                    توقف روی پیام‌های قبلاً تحویل‌داده‌شده به درگاه اثری ندارد.
                  </span>
                </div>
              )}
              {drafts.data.costs.map((cost) => (
                <p key={cost.currencyCode}>
                  برآورد کل کمپین · پیش‌نویس معتبر {num(cost.held)} · رزرو ارسال{" "}
                  {num(cost.submitted)} {cost.currencyCode}
                </p>
              ))}
              <p className="text-amber-900">
                ارسال واقعی هزینه دارد. پیش از تأیید، متن، نسخه و گیرندهٔ پیام را
                بررسی کنید. فقط سازندهٔ پیش‌نویس معتبر همین نسخه می‌تواند پیام را
                ارسال کند.
              </p>
              {drafts.data.items.length ? (
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr>
                        <th>مخاطب و درگاه</th>
                        <th>نسخه و وضعیت</th>
                        <th>برآورد هزینه</th>
                        <th>ثبت و انقضا</th>
                        <th>عملیات</th>
                      </tr>
                    </thead>
                    <tbody>
                      {drafts.data.items.map((x) => (
                        <tr key={x.id}>
                          <td>
                            {x.contactName} ·{" "}
                            <bdi dir="ltr">{x.maskedPhone}</bdi>
                            <br />
                            {x.channel}
                          </td>
                          <td>
                            {num(x.revision)} · {labels[x.status] ?? x.status}
                          </td>
                          <td>
                            {num(x.estimatedCost)} {x.currencyCode}
                          </td>
                          <td>
                            {stamp(x.createdAt)}
                            <br />
                            {stamp(x.expiresAt)}
                          </td>
                          <td>
                            {x.status === "Draft" ? (
                              <div className="row-actions">
                                <button
                                  className={secondary}
                                  disabled={
                                    x.revision !== c.revision ||
                                    !x.canSend ||
                                    !c.messageContent ||
                                    c.status !== "Review"
                                  }
                                  onClick={() => confirmSend(x)}
                                >
                                  ارسال واقعی یک پیامک
                                </button>
                                <button
                                  className={secondary}
                                  onClick={() => {
                                    if (
                                      confirm(
                                        "پیش‌نویس پیامک " +
                                          x.contactName +
                                          " لغو شود؟",
                                      )
                                    )
                                      void post(
                                        "sms-drafts/" + x.id + "/cancel",
                                        { revision: x.revision },
                                      );
                                  }}
                                >
                                  لغو پیش‌نویس
                                </button>
                              </div>
                            ) : (
                              "—"
                            )}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              ) : (
                <p>هنوز پیش‌نویسی ساخته نشده است.</p>
              )}
              <Pagination
                page={draftPage}
                pageSize={20}
                total={drafts.data.total}
                onPageChange={setDraftPage}
              />
            </>
          ))}
      </fieldset>
    </section>
  );
}

function ConfirmMessage({
  row,
  text,
  close,
  send,
}: {
  row: Draft;
  text: string;
  close: () => void;
  send: () => void;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  const [phrase, set] = useState("");
  useEffect(() => {
    const dialog = ref.current;
    dialog?.showModal();
    return () => dialog?.close();
  }, []);
  return (
    <dialog
      ref={ref}
      className="record-dialog"
      aria-labelledby="confirm-real-sms"
      onCancel={close}
    >
      <div className="dialog-header">
        <h2 id="confirm-real-sms">تأیید ارسال واقعی یک پیامک</h2>
      </div>
      <div className="p-5 space-y-3">
        <p className="text-amber-900">
          ارسال واقعی هزینه دارد. گیرنده، درگاه و متن این نسخه را بررسی کنید.
        </p>
        <p>
          <strong>{row.contactName}</strong> ·{" "}
          <bdi dir="ltr">{row.maskedPhone}</bdi> · {row.channel}
        </p>
        <p>
          هزینهٔ برآوردی {num(row.estimatedCost)} {row.currencyCode}
        </p>
        <blockquote
          dir="auto"
          className="rounded-lg bg-slate-50 p-4 whitespace-pre-wrap break-words max-h-52 overflow-auto"
        >
          {text}
        </blockquote>
        <label className="form-field">
          برای تأیید عبارت «ارسال» را وارد کنید
          <input
            autoComplete="off"
            value={phrase}
            onChange={(event) => set(event.target.value)}
          />
        </label>
      </div>
      <div className="dialog-actions">
        <button className={secondary} onClick={close}>
          انصراف
        </button>
        <button
          className={primary}
          disabled={phrase.trim() !== "ارسال"}
          onClick={send}
        >
          ارسال واقعی به همین گیرنده
        </button>
      </div>
    </dialog>
  );
}
