"use client";

export default function ErrorPage({ retry }: { error: Error & { digest?: string }; retry: () => void }) {
  return <main className="page-content"><section className="panel feedback-panel"><h1>مشکلی در نمایش صفحه پیش آمد</h1><p>لطفاً دوباره تلاش کنید.</p><button type="button" className="button button-primary" onClick={retry}>تلاش دوباره</button></section></main>;
}
