import Link from "next/link";
import { ChevronLeft } from "lucide-react";

const steps = [
  ["محصول", "/products/catalog"],
  ["گروه هدف", "/discovery/segments"],
  ["مخاطبان", "/contacts/people"],
  ["رضایت", "/contacts/permissions"],
  ["گفتگو", "/messages/inbox"],
  ["فرصت", "/sales/opportunities"],
  ["ارجاع", "/sales/handoffs"],
  ["پیشنهاد", "/sales/quotes"],
  ["معامله", "/sales/deals"],
  ["نتیجه", "/reports/sales"],
];

export function SalesPath({ path }: { path: string }) {
  if (!steps.some(([, href]) => path === href)) return null;
  return <nav aria-label="مسیر فروش" className="flex flex-wrap items-center gap-1 border-b border-slate-200 bg-white px-5 py-3 text-xs">
    {steps.map(([label, href], index) => <Link key={href} href={href}
      aria-current={path === href ? "page" : undefined}
      className="inline-flex items-center gap-1 rounded-lg px-2 py-2 text-slate-600 hover:bg-indigo-50 aria-[current=page]:bg-indigo-100 aria-[current=page]:font-bold aria-[current=page]:text-indigo-800">
      {label}{index < steps.length-1 && <ChevronLeft size={13} aria-hidden/>}
    </Link>)}
  </nav>;
}
