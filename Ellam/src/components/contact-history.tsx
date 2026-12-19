"use client";

import { useEffect, useRef, useState } from "react";
import { History } from "lucide-react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "./pagination";

type Change = { id: number; fieldName: string; newValue: string | null; actor: string; recordedAt: string };
const fields: Record<string, string> = {
  Name: "نام", OrganizationId: "شناسه کسب‌وکار", Position: "سمت",
  BusinessPhone: "شماره تجاری", DoNotContact: "منع تماس",
};

function HistoryPage({ id, page, select }: { id: string; page: number; select: (next: number) => void }) {
  const [data, setData] = useState<{ items: Change[]; total: number }>();
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    apiFetch("/api/v1/contacts/" + id + "/changes?page=" + page, { signal: controller.signal })
      .then(async response => {
        if (!response.ok) throw Error(response.status === 403 ? "مجوز مشاهده سوابق را ندارید." : "دریافت تاریخچه ممکن نشد.");
        setData(await response.json());
      })
      .catch(e => { if (!controller.signal.aborted) setError(e.message); });
    return () => controller.abort();
  }, [id, page]);
  if (error) return <p role="alert">{error}</p>;
  if (!data) return <p role="status">در حال دریافت…</p>;
  if (!data.total) return <p>هنوز تغییری ثبت نشده است.</p>;
  return <>
    <div className="table-wrap"><table><thead><tr><th>زمان</th><th>فیلد</th><th>مقدار ثبت‌شده</th><th>ثبت‌کننده</th></tr></thead>
      <tbody>{data.items.map(row => <tr key={row.id}><td>{new Date(row.recordedAt).toLocaleString("fa-IR")}</td>
        <td>{fields[row.fieldName] ?? row.fieldName}</td>
        <td>{row.fieldName === "DoNotContact" ? row.newValue === "True" ? "بله" : "خیر" : row.newValue || "—"}</td>
        <td>{row.actor}</td></tr>)}</tbody></table></div>
    <Pagination page={page} pageSize={20} total={data.total} onPageChange={select}/>
  </>;
}

export function ContactHistory({ id, name }: { id: string; name: string }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [page, setPage] = useState(0);
  return <>
    <button className="row-action" type="button" aria-label={"تاریخچه تغییرات " + name}
      onClick={() => { setPage(1); dialog.current?.showModal(); }}><History size={16}/></button>
    <dialog ref={dialog} aria-label="تاریخچه مخاطب" className="record-dialog" onClose={() => setPage(0)}>
      <div className="dialog-header"><h2>تاریخچه مخاطب · {name}</h2>
        <button type="button" className="button" onClick={() => dialog.current?.close()}>بستن</button></div>
      <div className="p-5">{page > 0 && <HistoryPage key={page} id={id} page={page} select={setPage}/>}</div>
    </dialog>
  </>;
}
