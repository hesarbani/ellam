"use client";
import { useState } from "react";
import { ChevronDown, Filter } from "lucide-react";
import { PersianDatePicker } from "@/components/persian-date-picker";
import { SearchableFilterSelect } from "@/components/searchable-filter-select";

export type OrganizationFiltersValue = { categoryId: string; categoryName: string; sourceId: string; sourceName: string; province: string; city: string; fromDate: string; toDate: string };
export const emptyOrganizationFilters: OrganizationFiltersValue = { categoryId: "", categoryName: "", sourceId: "", sourceName: "", province: "", city: "", fromDate: "", toDate: "" };

export function OrganizationFilters({ value, onChange }: { value: OrganizationFiltersValue; onChange: (value: OrganizationFiltersValue) => void }) {
  const [open, setOpen] = useState(false);
  const update = (patch: Partial<OrganizationFiltersValue>) => onChange({ ...value, ...patch });
  const count = [value.categoryId, value.sourceId, value.province.trim(), value.city.trim(), value.fromDate, value.toDate].filter(Boolean).length;
  return <section className="relative border-b border-slate-200 p-4" aria-label="فیلترهای کسب‌وکار">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <button type="button" className="button button-secondary" aria-expanded={open} aria-controls="organization-filter-panel" onClick={() => setOpen(!open)}><Filter size={16}/>{open ? "پنهان کردن فیلترها" : "نمایش فیلترها"}{count > 0 && <span className="rounded-full bg-indigo-100 px-2 py-0.5 text-xs text-indigo-700">{count.toLocaleString("fa-IR")} فعال</span>}<ChevronDown size={16} className={open ? "rotate-180" : ""}/></button>
      {count > 0 && <button type="button" className="button button-secondary" onClick={() => onChange(emptyOrganizationFilters)}>پاک کردن فیلترها</button>}
    </div>
    {open && <div id="organization-filter-panel" className="mt-4 grid grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3">
      <div className="form-field"><span>دسته‌بندی (شامل زیرمجموعه‌ها)</span><SearchableFilterSelect kind="category" value={value.categoryId} label={value.categoryName} onChange={(id, name) => update({ categoryId: id, categoryName: name })}/></div>
      <div className="form-field"><span>سایت منبع</span><SearchableFilterSelect kind="source" value={value.sourceId} label={value.sourceName} onChange={(id, name) => update({ sourceId: id, sourceName: name })}/></div>
      <label className="form-field">استان<input maxLength={100} value={value.province} onChange={event => update({ province: event.target.value })} placeholder="نام استان"/></label>
      <label className="form-field">شهر<input maxLength={100} value={value.city} onChange={event => update({ city: event.target.value })} placeholder="نام شهر"/></label>
      <div className="form-field"><label htmlFor="org-from-date">از تاریخ ثبت</label><PersianDatePicker id="org-from-date" value={value.fromDate} onChange={date => update({ fromDate: date, toDate: value.toDate && value.toDate < date ? "" : value.toDate })}/></div>
      <div className="form-field"><label htmlFor="org-to-date">تا تاریخ ثبت</label><PersianDatePicker id="org-to-date" value={value.toDate} min={value.fromDate || undefined} onChange={date => update({ toDate: date })}/></div>
    </div>}
  </section>;
}
