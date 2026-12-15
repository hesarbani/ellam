type Props = { page: number; pageSize: number; total: number; onPageChange: (page: number) => void };

export function Pagination({ page, pageSize, total, onPageChange }: Props) {
  const pages = Math.max(1, Math.ceil(total / pageSize));
  return <nav aria-label="صفحه‌بندی" className="panel-header"><span>صفحه {page.toLocaleString("fa-IR")} از {pages.toLocaleString("fa-IR")} · {total.toLocaleString("fa-IR")} مورد</span><div className="row-actions"><button type="button" className="button" disabled={page <= 1} onClick={() => onPageChange(page - 1)}>صفحه قبل</button><button type="button" className="button" disabled={page >= pages} onClick={() => onPageChange(page + 1)}>صفحه بعد</button></div></nav>;
}
