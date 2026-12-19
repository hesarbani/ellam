"use client";
import { useEffect, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";
import styles from "./sales-report.module.css";

const stages = ["Identified", "Qualified", "Proposal", "Negotiation", "Won", "Lost"];
const tasks = ["Open", "InProgress", "Completed", "Cancelled"];
const labels: Record<string, string> = {
  All: "کل فرصت‌ها", Decided: "فرصت‌های مختومه", Contracts: "قراردادها",
  Identified: "شناسایی‌شده", Qualified: "واجد شرایط", Proposal: "پیشنهاد",
  Negotiation: "مذاکره", Won: "موفق", Lost: "ازدست‌رفته",
  Open: "باز", InProgress: "در حال انجام", Completed: "تکمیل‌شده", Cancelled: "لغوشده",
};
type Counts = Record<string, number> & { winRatePercent: number | null };
type Row = {
  id: string; title: string; createdAt: string; assignee: string;
  dueOn?: string; opportunity?: string; organization?: string; product?: string;
  stage: string; expectedValue?: number; lostReason?: string;
  signed?: string; currencyCode?: string; total?: number;
};
type Details = {
  items: Row[]; total: number; pageSize: number;
  currencies?: { currency: string; count: number; total: number }[];
};
const format = (n?: number | null) => n?.toLocaleString("fa-IR") ?? "—";
const date = (d?: string) => d ? new Date(d).toLocaleDateString("fa-IR", {timeZone:"UTC"}) : "—";

function useReport<T>(path: string) {
  const [result, setResult] = useState<{ path: string; data?: T; error?: string }>();
  const [retry, setRetry] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      try {
        const response = await apiFetch("/api/v1/reports/sales" + path, { signal: controller.signal });
        if (response.status === 401) throw Error("برای مشاهده گزارش وارد حساب شوید.");
        if (response.status === 403) throw Error("نقش شما مجوز مشاهده این گزارش را ندارد.");
        if (response.status === 400) throw Error("بازه تاریخ و فیلترها را بررسی کنید. حداکثر بازه ده سال است.");
        if (!response.ok) throw Error("دریافت گزارش ممکن نشد.");
        const data: T = await response.json();
        if (!controller.signal.aborted) setResult({ path, data });
      } catch (error) {
        if (!controller.signal.aborted) setResult({ path, error: error instanceof Error ? error.message : "خطای ارتباط با سرور" });
      }
    }
    void load();
    return () => controller.abort();
  }, [path, retry]);
  const current = result?.path === path ? result : undefined;
  return { data: current?.data, status: current?.data ? null :
    <div role="status" className="notice">{current?.error ?? "در حال دریافت گزارش…"}
      {current?.error && <button className="button button-secondary" onClick={() => {setResult(undefined); setRetry(retry + 1);}}>تلاش دوباره</button>}
    </div> };
}

function Records({ query, metric }: { query: string; metric: string }) {
  const [page, setPage] = useState(1);
  const isTask = tasks.includes(metric);
  const financial = metric === "Contracts";
  const { data, status } = useReport<Details>((financial ? "/contracts?" : "/records?metric=" + metric + "&") + "page=" + page + "&" + query);
  const columns = financial ? ["فرصت", "ایجاد فرصت", "ثبت قرارداد", "مبلغ قرارداد", "فاصله تا ثبت"] :
    isTask ? ["وظیفه", "ایجاد", "مسئول", "سررسید", "فرصت مرتبط"] :
    ["فرصت", "ایجاد", "کسب‌وکار", "محصول", "مسئول", "مرحله", "ارزش برآوردی", "دلیل باخت"];
  return <section className="panel table-panel">
    <div className="panel-header"><h2>{isTask ? "وظایف " : ""}{labels[metric]} {data && " · " + format(data.total)}</h2></div>
    {status}
    {financial && data && <div className="notice">مبنای فیلتر تاریخ، ایجاد فرصت است. مبلغ قرارداد با دریافتی نقدی تفاوت دارد.
      {data.currencies?.map(c => <p key={c.currency}>{format(c.count)} قرارداد به ارزش {format(c.total)} {c.currency}</p>)}
    </div>}
    {data && (data.items.length ? <div className="table-wrap"><table>
      <thead><tr>{columns.map(c => <th key={c}>{c}</th>)}</tr></thead>
      <tbody>{data.items.map(r => <tr key={r.id}>
        <td>{r.title}</td><td>{date(r.createdAt)}</td>
        {financial ? <><td>{date(r.signed)}</td><td>{format(r.total)} {r.currencyCode}</td>
          <td>{r.signed ? format(Math.floor((Date.parse(r.signed) - Date.parse(r.createdAt))/86400000)) + " روز" : "—"}</td></> :
          isTask ? <><td>{r.assignee || "—"}</td><td>{date(r.dueOn)}</td><td>{r.opportunity || "—"}</td></> :
          <><td>{r.organization || "—"}</td><td>{r.product || "—"}</td><td>{r.assignee || "—"}</td>
            <td>{labels[r.stage]}</td><td>{format(r.expectedValue)}</td><td>{r.lostReason || "—"}</td></>}
      </tr>)}</tbody>
    </table></div> : <div className="notice">برای این انتخاب رکوردی وجود ندارد.</div>)}
    {data && (page > 1 || data.total > data.pageSize) && <div className={styles.actions}>
      <button className="button button-secondary" disabled={page === 1} onClick={() => setPage(page - 1)}>قبلی</button>
      صفحه {format(page)} از {format(Math.ceil(data.total/data.pageSize))}
      <button className="button button-secondary" disabled={page * data.pageSize >= data.total} onClick={() => setPage(page + 1)}>بعدی</button>
    </div>}
  </section>;
}

export function SalesReport() {
  const [query, setQuery] = useState("");
  const [metric, setMetric] = useState("All");
  const { data: counts, status } = useReport<Counts>("?" + query);
  function bars(title: string, keys: string[]) {
    if (!counts) return null;
    const values = keys.map(k => counts[k[0].toLowerCase() + k.slice(1)]);
    const total = values.reduce((a,b) => a+b, 0);
    return <section className={"panel " + styles.chart}>
      <h2>{title} · {format(total)}</h2>
      {!total ? <p>رکوردی ثبت نشده است.</p> : keys.map((k,i) =>
        <button key={k} aria-pressed={metric === k} onClick={() => setMetric(k)}>
          {labels[k]}<progress aria-label={labels[k]} value={values[i]} max={total}/>{format(values[i])}
        </button>)}
    </section>;
  }
  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / گزارش‌ها / عملکرد فروش</div>
    <div className="page-heading"><div><h1>عملکرد فروش</h1>
      <p>وضعیت فعلی بر اساس تاریخ ایجاد به وقت UTC. با انتخاب هر شاخص، ردیف‌های آن را ببینید.</p>
    </div></div>
    <form className={"panel " + styles.filters} onReset={() => setQuery("")} onSubmit={event => {
      event.preventDefault();
      const params = new URLSearchParams();
      new FormData(event.currentTarget).forEach((value,key) => {
        if (typeof value === "string" && value.trim()) params.set(key,value.trim());
      });
      setQuery(params.toString());
    }}>
      {[["from","از تاریخ"],["to","تا تاریخ"],["organization","کسب‌وکار"],["product","محصول"],["source","منبع"],["assignee","مسئول"]].map(([key,title],i) =>
        <label key={key} className="form-field">{title}<input type={i < 2 ? "date" : "search"} name={key} maxLength={120}/></label>)}
      <button className="button button-primary">اعمال فیلتر</button>
      <button type="reset" className="button button-secondary">پاک کردن</button>
    </form>
    {status}
    {counts && <>
      <div className={styles.grid}>
        {[
          ["All", "کل فرصت‌ها", format(counts.opportunities), "ارزش برآوردی " + format(counts.expectedValueTotal)],
          ["Decided", "نرخ برد", counts.winRatePercent == null ? "—" : format(counts.winRatePercent) + "٪", format(counts.won) + " موفق از " + format(counts.decided) + " مختومه"],
          ["Won", "ارزش برآوردی موفق‌ها", format(counts.wonExpectedValue), "مشاهده فرصت‌های موفق"],
          ["Contracts", "قراردادها", "مبالغ به تفکیک ارز", "ویژه نقش‌های مالی مجاز"]
        ].map(([key,title,value,detail]) => <button key={key} className={"stat-card " + styles.card}
          aria-pressed={metric === key} onClick={() => setMetric(key)}>{title}<strong>{value}</strong>{detail}</button>)}
      </div>
      <div className={styles.grid}>{bars("مرحله فعلی فرصت‌ها", stages)}{bars("وضعیت وظایف",tasks)}</div>
      <Records key={query + ":" + metric} query={query} metric={metric}/>
    </>}
  </main>;
}
