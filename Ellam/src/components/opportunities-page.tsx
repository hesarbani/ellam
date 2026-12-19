"use client";
import { useEffect, useRef, useState, type ReactNode, type FormEvent } from "react";
import Link from "next/link";
import { Pencil, Plus, Search, Trash2, X } from "lucide-react";
import { apiFetch } from "@/lib/api";
import { DeleteDialog } from "@/components/record-dialog";
import { Pagination } from "@/components/pagination";
import { PersianDatePicker } from "@/components/persian-date-picker";
import styles from "./opportunities.module.css";

type Reference = { id: string; name: string };
type Opportunity = {
  id: string; title: string; organizationId: string; productId: string; evidence: string;
  stage: string; revision: number; assignedTo: string; expectedValue: number | null; lostReason: string;
};
type Entry = { row: Opportunity; product: string; organization: string };
type Pipeline = {
  items: Entry[]; counts: { stage: string; total: number }[]; canEdit: boolean; canDelete: boolean;
};
type FileData = {
  row: Opportunity; product: { priceModel: string; priceUnit: string; currencyCode: string | null; minimumOrderQuantity: number };
  contact: Reference | null; contract: string | null; total: number;
  quotes: { versionNo: number; priceRevision: number; quantity: number; priceUnit: string;
    unitPrice: number; total: number; currencyCode: string; terms: string; validUntil: string }[];
  events: { revision: number; stageName: string; actionName: string; actorId: string;
    assignedTo: string; occurredAt: string; contractNumber: string | null }[];
};
const stages: Record<string, string> = { Identified: "شناسایی‌شده", Qualified: "واجد شرایط", Proposal: "پیشنهاد", Negotiation: "مذاکره", Won: "موفق", Lost: "از دست‌رفته" };
const actions: Record<string, string> = { Created: "ایجاد", Edited: "ویرایش", Assigned: "ارجاع", Stage: "تغییر مرحله", Quote: "پیشنهاد", Contract: "قرارداد" };
const views: Record<string, [string, string, string, string[]]> = {
  quotes: ["پیشنهادها و پیش‌فاکتورها", "صدور نسخه جدید در مرحله پیشنهاد یا مذاکره و بررسی سوابق قیمت.", "نسخه‌های پیشنهاد", ["Proposal", "Negotiation", "Won"]],
  handoffs: ["تحویل به کارشناس", "مخاطب کسب‌وکار و کارشناس فعال را برای فرصت باز تعیین کنید.", "ارجاع پرونده", ["Identified", "Qualified", "Proposal", "Negotiation"]],
  deals: ["معاملات", "بررسی نتیجه مذاکره و ثبت شماره قرارداد بر اساس آخرین پیشنهاد معتبر.", "معامله و قرارداد", ["Negotiation", "Won"]],
  opportunities: ["فرصت‌های فروش", "برای مشاهده فرصت‌های هر مرحله، آن را در قیف فروش انتخاب کنید.", "پرونده فروش", Object.keys(stages)],
};
const base = "/api/v1/opportunities/";
const fa = (n: number) => n.toLocaleString("fa-IR");
const day = (s: string) => new Date(s + "T12:00:00").toLocaleDateString("fa-IR");

async function request<T>(url: string, signal?: AbortSignal, method = "GET", data?: object): Promise<T> {
  const response = await apiFetch(url, { signal, method,
    headers: data ? { "Content-Type": "application/json" } : undefined, body: JSON.stringify(data) });
  if (!response.ok) {
    const message = (await response.json().catch(() => null))?.error;
    throw new Error(message || (response.status === 403 ? "دسترسی لازم را ندارید." : response.status === 401 ? "دوباره وارد شوید." : "درخواست انجام نشد. اطلاعات را بررسی کنید."));
  }
  return response.status === 204 ? undefined as T : response.json();
}

function useData<T>(url: string, delay = 0): { data?: T; error?: string } {
  const [result, setResult] = useState<{ url: string; data?: T; error?: string }>();
  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      try {
        const data = await request<T>(url, controller.signal);
        if (!controller.signal.aborted) setResult({ url, data });
      } catch (e) {
        if (!controller.signal.aborted) setResult({ url, error: (e as Error).message });
      }
    }, delay);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [url, delay]);
  return result?.url === url ? result : {};
}

function Lookup({ title, path, initial, name }: { title: string; path: string; initial?: Reference | null; name: string }) {
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState(initial);
  const { data, error } = useData<{ items: Reference[]; total: number }>(path + new URLSearchParams({ page: String(page), pageSize: "20", search: query }), 220);
  const choices = data?.items ?? [];
  return <div className="form-field">
    <label htmlFor={name}>{title}</label>
    <input placeholder={"جستجوی " + title} aria-label={"جستجوی " + title} value={query} maxLength={150}
      onChange={e => { setQuery(e.target.value); setPage(1); }} onKeyDown={e => { if (e.key === "Enter") e.preventDefault(); }} />
    <select required name={name} id={name} value={selected?.id ?? ""} onChange={e => setSelected(choices.find(x => x.id === e.target.value))}>
      <option value="">{data ? (choices.length ? "انتخاب کنید" : "موردی پیدا نشد") : "در حال دریافت…"}</option>
      {selected && !choices.some(x => x.id === selected.id) && <option value={selected.id}>{selected.name}</option>}
      {choices.map(x => <option value={x.id} key={x.id}>{x.name}{x.id !== x.name && " · " + x.id.slice(0,8)}</option>)}
    </select>
    {error && <span role="alert">{error}</span>}
    {data && data.total > 20 && <Pagination page={page} pageSize={20} total={data.total} onPageChange={setPage} />}
  </div>;
}

function Dialog({ title, children, busy, error, close }: { title: string; children: ReactNode; busy: boolean; error: string; close: () => void }) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => { const dialog = ref.current; dialog?.showModal(); return () => dialog?.close(); }, []);
  return <dialog ref={ref} className={"record-dialog " + styles.dialog} aria-label={title} onCancel={e => { e.preventDefault(); if (!busy) close(); }}>
    <div className="dialog-header"><h2>{title}</h2><button className="icon-button" disabled={busy} onClick={close} aria-label="بستن"><X /></button></div>
    {error && <p className="form-error" role="alert">{error}</p>}
    <fieldset className="record-fieldset" disabled={busy}>{children}</fieldset>
  </dialog>;
}

type Submit = (path: string, method: string, data?: object) => Promise<void>;
function FileView({ entry, refresh, submit }: { entry: Entry; refresh: number; submit: Submit }) {
  const [page, setPage] = useState(1);
  const [until, setUntil] = useState("");
  const url = base + entry.row.id + "/";
  const { data, error } = useData<FileData>(url + "file?page=" + page + "&refresh=" + refresh);
  if (!data) return <p role="status">{error || "در حال دریافت پرونده…"}</p>;
  const { row, product, contact, quotes, events, contract } = data;
  const { revision, stage } = row;
  const next = Object.keys(stages)[Object.keys(stages).indexOf(stage) + 1];
  const open = !["Lost", "Won"].includes(stage);
  const quote = quotes[0];
  const negotiated = product.priceModel === "Negotiated";
  function send(e: FormEvent<HTMLFormElement>, path: string) {
    e.preventDefault();
    const fields = new FormData(e.currentTarget);
    const values = Object.fromEntries(fields);
    void submit(url + path, path === "link" ? "PUT" : "POST", {
      ...values, revision, ...(path === "quotes" && { quantity: Number(values.quantity), validUntil: until,
        negotiatedPrice: negotiated ? Number(values.price) : null }),
      ...(path === "contracts" && { versionNo: quote.versionNo }),
      ...(path === "stage" && { stage: "Lost" })
    });
  }
  return <div className={styles.file}>
    <p>{entry.organization} · {entry.product} · <strong>{stages[stage]}</strong></p>
    <p>{row.evidence || "شواهد ثبت نشده"} {row.lostReason && " · دلیل باخت " + row.lostReason}</p>
    <p>مخاطب {contact?.name || "نامشخص"} · مسئول {row.assignedTo || "نامشخص"}</p>
    {contract && <strong>قرارداد شماره {contract}</strong>}
    {page === 1 && open && <>
      <details open={!contact || !row.assignedTo}>
        <summary>انتخاب مخاطب و ارجاع به کارشناس</summary>
        <form key={revision} onSubmit={e => send(e, "link")}>
          <div className="dialog-fields">
            <Lookup name="contactId" title="مخاطب کسب‌وکار" path={url + "choices?kind=contacts&"} initial={contact}/>
            <Lookup name="assignedTo" title="کارشناس" path={url + "choices?kind=agents&"} initial={row.assignedTo ? { id: row.assignedTo, name: row.assignedTo } : null}/>
          </div>
          <button className="button button-secondary">ثبت ارجاع</button>
        </form>
      </details>
      <div className={styles.toolbar}>
        <button className="button button-primary" type="button" onClick={() => void submit(url + "stage", "POST", { revision, stage: next })}>
          {next === "Won" ? "ثبت موفقیت بدون قرارداد" : "انتقال به " + stages[next]}
        </button>
        <details><summary>ثبت باخت</summary>
          <form onSubmit={e => send(e, "stage")} className="form-field">
            <input name="lostReason" required maxLength={500} placeholder="دلیل باخت" aria-label="دلیل باخت"/>
            <button className="button button-secondary">تأیید باخت</button>
          </form>
        </details>
      </div>
      {["Proposal", "Negotiation"].includes(stage) && contact && <details open={!quote}>
        <summary>صدور نسخه جدید پیشنهاد</summary>
        <form onSubmit={e => send(e, "quotes")}>
          <div className="dialog-fields">
            <label className="form-field">تعداد ({product.priceUnit})
              <input name="quantity" type="number" step="0.001" min={product.minimumOrderQuantity} defaultValue={product.minimumOrderQuantity} required/>
            </label>
            <div className="form-field"><label htmlFor="until">اعتبار تا</label><PersianDatePicker id="until" value={until} onChange={setUntil}/></div>
            {negotiated && <label className="form-field">قیمت توافقی هر واحد {product.currencyCode}
              <input name="price" type="number" step="0.01" min="0.01" required/>
            </label>}
            {negotiated && !product.currencyCode && <label className="form-field">ارز<select name="currencyCode"><option value="IRR">ریال</option><option value="IRT">تومان</option></select></label>}
            <label className="form-field">شرایط پیشنهاد<textarea name="terms" maxLength={1000}/></label>
          </div>
          <button disabled={!until} className="button button-primary">ثبت پیشنهاد با نرخ {negotiated ? "توافقی" : "محصول"}</button>
        </form>
      </details>}
    </>}
    {page === 1 && quote && !contract && ["Negotiation","Won"].includes(stage) &&
      <form className="form-field" onSubmit={e => send(e, "contracts")}>
        <label htmlFor="contractNumber">ثبت قطعی معامله بر اساس پیشنهاد {fa(quote.versionNo)} به مبلغ {fa(quote.total)} {quote.currencyCode}</label>
        <input id="contractNumber" name="contractNumber" maxLength={80} required placeholder="شماره قرارداد"/>
        <button className="button button-primary">تأیید قرارداد و ثبت فروش موفق</button>
      </form>}
    <h3>نسخه‌های پیشنهاد</h3>
    {!quotes.length && <span>در این صفحه پیشنهادی ثبت نشده است.</span>}
    {quotes.map(q => <article key={q.versionNo}>
      <strong>نسخه {fa(q.versionNo)} · {fa(q.total)} {q.currencyCode}</strong>
      <p>{fa(q.quantity)} {q.priceUnit} × {fa(q.unitPrice)} · نسخه نرخ {fa(q.priceRevision)} · معتبر تا {day(q.validUntil)}</p>
      {q.terms}
    </article>)}
    <h3>تاریخچه پرونده</h3>
    {events.map(e => <article key={e.revision}>
      {actions[e.actionName]} · {stages[e.stageName]} · {new Date(e.occurredAt).toLocaleString("fa-IR")} {e.contractNumber}
      <p>ثبت‌کننده {e.actorId} · مسئول {e.assignedTo || "نامشخص"}</p>
    </article>)}
    <Pagination page={page} pageSize={10} total={data.total} onPageChange={setPage}/>
  </div>;
}

export function OpportunitiesPage({ mode = "opportunities" }: { mode?: string }) {
  const [title, description, action, visible] = views[mode] ?? views.opportunities;
  const [stage, setStage] = useState("");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [refresh, setRefresh] = useState(0);
  const [file, setFile] = useState<Entry>();
  const [editing, setEditing] = useState<Entry | "new">();
  const [deleting, setDeleting] = useState<Opportunity>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    const requested = new URLSearchParams(location.search).get("stage") ?? "";
    const timer = window.setTimeout(() => setStage(visible.includes(requested) ? requested : ""), 0);
    return () => window.clearTimeout(timer);
  }, [visible]);
  const params = new URLSearchParams({ mode, search: query.trim(), page: String(page), refresh: String(refresh) });
  if (stage) params.set("stage", stage);
  const result = useData<Pipeline>(base + "pipeline?" + params, 220);
  const data = result.data;
  const count = (name: string) => data?.counts.filter(x => !name || x.stage === name).reduce((n,x) => n+x.total, 0) ?? 0;
  const editingRow = editing === "new" ? undefined : editing;
  function close() { setError(""); setFile(undefined); setEditing(undefined); setDeleting(undefined); }
  const submit: Submit = async (path, method, values) => {
    if (busy) return;
    setBusy(true); setError("");
    try {
      await request(path, undefined, method, values);
      if (!file) close();
      if (page > 1 && data?.items.length === 1 && (deleting || file || query)) setPage(page - 1);
      setRefresh(n => n + 1);
    } catch (e) { setError((e as Error).message); }
    finally { setBusy(false); }
  };
  function save(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const values = Object.fromEntries(new FormData(e.currentTarget));
    void submit(base + (editingRow?.row.id ?? ""), editingRow ? "PUT" : "POST", {
      ...values, assignedTo: editingRow?.row.assignedTo ?? "", revision: editingRow?.row.revision,
      expectedValue: values.expectedValue ? Number(values.expectedValue) : null,
    });
  }
  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / فروش / {title}</div>
    <div className="page-heading"><div><h1>{title}</h1><p>{description}</p></div>
      {data?.canEdit && mode === "opportunities" && <button className="button button-primary" onClick={() => setEditing("new")}><Plus size={18}/>فرصت جدید</button>}
    </div>
    {mode === "opportunities" && data && count("")>0 && <section className={styles.summary} aria-label="توزیع فرصت‌ها در مراحل فروش">
      <div className={styles.steps}>
        {visible.filter(name=>name!=="Lost").map(name=><button type="button" key={name}
          aria-pressed={name===stage} onClick={()=>{setStage(name);setPage(1);}}>
          {stages[name]} · {fa(count(name))}
        </button>)}
      </div>
      <div><h2>وضعیت فعلی فرصت‌ها</h2>
        <p>باز · {fa(count("")-count("Won")-count("Lost"))}</p>
        <p>از دست‌رفته · {fa(count("Lost"))}</p>
        <p>نرخ برد از مختومه‌ها · {count("Won")+count("Lost")>0 ?
          (count("Won")/(count("Won")+count("Lost"))).toLocaleString("fa-IR",{style:"percent",maximumFractionDigits:1}) : "—"}</p>
        <Link href="/reports/sales" className="button button-secondary">جزئیات گزارش فروش</Link>
      </div>
    </section>}
    <nav className={styles.funnel} aria-label="قیف فروش">
      {["", ...visible].map(name => <button key={name} aria-pressed={name === stage} onClick={() => { setStage(name); setPage(1); }}>
        {stages[name] ?? "همه"}<strong>{data ? fa(count(name)) : "…"}</strong>
      </button>)}
    </nav>
    <section className="panel table-panel">
      <div className="panel-header"><h2>{stages[stage] ?? title}</h2>
        <label className="search-box"><Search size={17}/><input aria-label="جستجوی فرصت" maxLength={150} value={query} onChange={e => { setPage(1); setQuery(e.target.value); }} placeholder="عنوان، مسئول یا شواهد…"/></label>
      </div>
      {result.error && <div role="alert" className="notice">{result.error}<button className="button" onClick={() => setRefresh(n=>n+1)}>تلاش دوباره</button></div>}
      {!data && !result.error && <div className="empty-state">در حال دریافت…</div>}
      {data && <>
        <div className="table-wrap"><table>
          <thead><tr><th>عنوان</th><th>کسب‌وکار</th><th>محصول</th><th>مرحله</th><th>مسئول</th><th>ارزش مورد انتظار</th><th>عملیات</th></tr></thead>
          <tbody>{data.items.map(entry => {
            const { row } = entry;
            return <tr key={row.id}><td>{row.title}</td><td>{entry.organization}</td><td>{entry.product}</td><td>{stages[row.stage]}</td>
              <td>{row.assignedTo || "—"}</td><td>{row.expectedValue == null ? "—" : fa(row.expectedValue)}</td>
              <td><div className="row-actions">
                {data.canEdit && <button className="button button-secondary" onClick={() => setFile(entry)}>{action}</button>}
                {mode === "opportunities" && row.stage === "Identified" && <>
                  {data.canEdit && <button className="row-action" aria-label={"ویرایش " + row.title} onClick={() => setEditing(entry)}><Pencil size={16}/></button>}
                  {data.canDelete && <button className="row-action delete-action" aria-label={"حذف " + row.title} onClick={() => setDeleting(row)}><Trash2 size={16}/></button>}
                </>}
              </div></td>
            </tr>;
          })}</tbody>
        </table></div>
        {!data.items.length && <div className="empty-state">فرصتی در این فهرست نیست.</div>}
        <Pagination page={page} pageSize={20} total={count(stage)} onPageChange={setPage}/>
      </>}
    </section>
    {file && <Dialog title={file.row.title} busy={busy} close={close} error={error}><FileView entry={file} refresh={refresh} submit={submit}/></Dialog>}
    {editing && <Dialog title={editingRow ? "ویرایش فرصت" : "فرصت جدید"} busy={busy} close={close} error={error}>
      <form onSubmit={save}>
        <div className="dialog-fields">
          <label className="form-field">عنوان فرصت<input name="title" defaultValue={editingRow?.row.title} maxLength={150} required/></label>
          <label className="form-field">ارزش مورد انتظار<input name="expectedValue" type="number" step="0.01" min="0" defaultValue={editingRow?.row.expectedValue ?? ""}/></label>
          <Lookup name="organizationId" title="کسب‌وکار" path="/api/v1/lists/organizations?" initial={editingRow && { id: editingRow.row.organizationId, name: editingRow.organization }}/>
          <Lookup name="productId" title="محصول" path="/api/v1/lists/products?" initial={editingRow && { id: editingRow.row.productId, name: editingRow.product }}/>
          <label className="form-field">شواهد<textarea name="evidence" maxLength={1000} defaultValue={editingRow?.row.evidence}/></label>
        </div>
        <p className="dialog-fields">برای تعیین مخاطب و مسئول، پس از ذخیره پرونده فروش را باز کنید.</p>
        <div className="dialog-actions"><button className="button button-primary">ذخیره فرصت</button></div>
      </form>
    </Dialog>}
    {deleting && <DeleteDialog sample={false} name={deleting.title} error={error} saving={busy} onClose={close}
      onConfirm={() => void submit(base + deleting.id + "?revision=" + deleting.revision, "DELETE")}/>}
  </main>;
}



