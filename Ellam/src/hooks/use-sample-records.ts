"use client";
import { useMemo, useState } from "react";

export type SampleRecord = { id: string; values: string[] };

function normalizeSearch(value: string) {
  return value.normalize("NFKC").toLocaleLowerCase("fa").replace(/[يى]/g, "ی").replace(/ك/g, "ک").replace(/[٠-٩۰-۹]/g, (digit) => {
    const code = digit.charCodeAt(0);
    return String(code >= 0x6f0 ? code - 0x6f0 : code - 0x660);
  }).replace(/[\u064B-\u065F\u0670\u200c\u200d]/g, "").replace(/\s+/g, " ").trim();
}

export function useSampleRecords(initialRows: string[][]) {
  const [records, setRecords] = useState<SampleRecord[]>(() => initialRows.map((values, index) => ({ id: `sample-${index}`, values })));
  const [query, setQuery] = useState("");
  const filteredRecords = useMemo(() => {
    const term = normalizeSearch(query);
    return term ? records.filter(({ values }) => values.some((cell) => normalizeSearch(cell).includes(term))) : records;
  }, [query, records]);
  function save(values: string[], id?: string) {
    const newId = id ?? `local-${Date.now()}-${Math.random().toString(36).slice(2)}`;
    setRecords((current) => id ? current.map((record) => record.id === id ? { ...record, values } : record) : [{ id: newId, values }, ...current]);
  }
  function remove(id: string) { setRecords((current) => current.filter((record) => record.id !== id)); }
  return { records, filteredRecords, query, setQuery, save, remove };
}
