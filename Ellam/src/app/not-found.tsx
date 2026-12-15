import Link from "next/link";

export default function NotFound() {
  return <main className="page-content"><section className="panel feedback-panel"><span className="feedback-code">۴۰۴</span><h1>صفحه پیدا نشد</h1><p>آدرس واردشده وجود ندارد یا تغییر کرده است.</p><Link href="/" className="button button-primary">بازگشت به پیشخوان</Link></section></main>;
}
