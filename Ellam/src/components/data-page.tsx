"use client";
import Link from "next/link";
import { useState } from "react";
import { Search, FileText, ChevronLeft, Plus, Pencil, Trash2 } from "lucide-react";
import type { PageDefinition, SectionDefinition } from "@/config/navigation";
import { getPageActions } from "@/config/page-actions";
import { useSampleRecords, type SampleRecord } from "@/hooks/use-sample-records";
import { DeleteDialog, RecordDialog } from "@/components/record-dialog";
import { Pagination } from "@/components/pagination";

export function DataPage({ group, page }: { group: SectionDefinition; page: PageDefinition }) {
  const { records, filteredRecords, query, setQuery, save, remove } = useSampleRecords(page.rows);
  const actions = getPageActions(group.slug, page.slug);
  const [editing, setEditing] = useState<SampleRecord | "new" | null>(null);
  const [deleting, setDeleting] = useState<SampleRecord | null>(null);
  const [requestedPage, setRequestedPage] = useState(1);
  const pageSize = 20;
  const currentPage = Math.min(requestedPage, Math.max(1, Math.ceil(filteredRecords.length / pageSize)));
  const visibleRecords = filteredRecords.slice((currentPage - 1) * pageSize, currentPage * pageSize);
  const fields = [...page.columns, ...(actions.extraFields ?? [])];
  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link><ChevronLeft size={14}/><span>{group.label}</span><ChevronLeft size={14}/><strong>{page.label}</strong></div>
    <div className="page-heading"><div><div className="eyebrow"><span/> {group.label}</div><h1>{page.label}</h1><p>{page.description}</p></div><div className="heading-actions"><span className="sample-label">نمایش اطلاعات نمونه</span>{actions.add && <button type="button" className="button button-primary" onClick={() => setEditing("new")}><Plus size={18}/>{actions.add}</button>}</div></div>
    <div className="notice"><div className="notice-icon"><FileText size={19}/></div><div><strong>محیط نمایشی</strong><p>اطلاعات نمونه‌اند؛ تغییرات فقط در همین صفحه باقی می‌مانند و پس از خروج یا بازخوانی حذف می‌شوند.</p></div></div>
    <section className="panel table-panel"><div className="panel-header"><div><h2>فهرست {page.label}</h2><p>{records.length.toLocaleString("fa-IR")} مورد نمونه</p></div><div className="table-tools"><label className="search-box"><Search size={17}/><span className="sr-only">جستجو در فهرست</span><input value={query} onChange={(event) => { setRequestedPage(1); setQuery(event.target.value); }} placeholder="جستجو در فهرست..."/></label></div></div>
      <div className="table-wrap"><table><thead><tr>{page.columns.map((column) => <th key={column} scope="col">{column}</th>)}{(actions.edit || actions.remove) && <th scope="col">عملیات</th>}</tr></thead><tbody>{visibleRecords.map((record) => <tr key={record.id}>{page.columns.map((column, index) => { const cell = record.values[index] || "—"; return <td key={column}>{column === "وضعیت" ? <span className={`status ${["تأیید شده", "فعال", "منتشر شده", "تکمیل شده"].includes(cell) ? "status-green" : ""}`}><i/>{cell}</span> : index === 0 ? <span className="row-title"><span className="row-avatar">{cell.slice(0, 1)}</span><strong>{cell}</strong></span> : cell}</td>; })}{(actions.edit || actions.remove) && <td><div className="row-actions">{actions.edit && <button type="button" className="row-action" onClick={() => setEditing(record)} aria-label={`ویرایش ${record.values[0]}`} title="ویرایش"><Pencil size={16}/></button>}{actions.remove && <button type="button" className="row-action delete-action" onClick={() => setDeleting(record)} aria-label={`حذف ${record.values[0]}`} title="حذف"><Trash2 size={16}/></button>}</div></td>}</tr>)}</tbody></table>{filteredRecords.length === 0 && <div className="empty-state" role="status">{query ? `نتیجه‌ای برای «${query}» پیدا نشد.` : "هنوز موردی در این فهرست وجود ندارد."}</div>}</div>
      <Pagination page={currentPage} pageSize={pageSize} total={filteredRecords.length} onPageChange={setRequestedPage}/>
    </section>
    {editing && <RecordDialog key={editing === "new" ? "new" : editing.id} title={editing === "new" ? actions.add || "افزودن مورد" : `ویرایش ${editing.values[0]}`} fields={fields} statusOptions={actions.statuses ?? Array.from(new Set(page.rows.map((row) => row[page.columns.indexOf("وضعیت")]).filter(Boolean)))} record={editing === "new" ? undefined : editing} onClose={() => setEditing(null)} onSave={(values) => { save(values, editing === "new" ? undefined : editing.id); setEditing(null); }} />}
    {deleting && <DeleteDialog name={deleting.values[0]} onClose={() => setDeleting(null)} onConfirm={() => { remove(deleting.id); setDeleting(null); }} />}
  </main>;
}
