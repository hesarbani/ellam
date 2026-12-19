"use client";
import DatePicker from "react-multi-date-picker";
import DateObject from "react-date-object";
import persian from "react-date-object/calendars/persian";
import persianFa from "react-date-object/locales/persian_fa";
import gregorian from "react-date-object/calendars/gregorian";
import gregorianEn from "react-date-object/locales/gregorian_en";

export function PersianDatePicker({ id, value, min, disabled = false, onChange }: { id: string; value: string; min?: string; disabled?: boolean; onChange: (value: string) => void }) {
  const asDate = (date: string) => new Date(`${date}T12:00:00`);
  return <div className="persian-datepicker"><DatePicker onOpenPickNewDate={false} id={id} disabled={disabled} calendar={persian} locale={persianFa} format="YYYY/MM/DD" value={value ? asDate(value) : ""} minDate={min ? asDate(min) : undefined} editable={false} calendarPosition="bottom-right" placeholder="انتخاب تاریخ شمسی" onChange={(date) => { if (!disabled) onChange(date ? new DateObject(date).convert(gregorian, gregorianEn).format("YYYY-MM-DD") : ""); }} /><button type="button" className="clear-date" disabled={disabled || !value} onClick={() => onChange("")} aria-label="پاک کردن تاریخ">پاک کردن</button></div>;
}
