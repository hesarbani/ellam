"use client";
import { useState } from "react";
import { useRouter } from "next/navigation";
import { apiFetch } from "@/lib/api";

export default function ChangePasswordPage() {
  const router = useRouter();
  const [current, setCurrent] = useState(""); const [next, setNext] = useState(""); const [confirm, setConfirm] = useState(""); const [error, setError] = useState(""); const [busy, setBusy] = useState(false);
  async function submit(event: React.FormEvent<HTMLFormElement>) { event.preventDefault(); setError(""); if (next !== confirm) { setError("تکرار گذرواژه با گذرواژه جدید یکسان نیست."); return; } setBusy(true); try { const response = await apiFetch("/api/v1/auth/change-password", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ currentPassword: current, newPassword: next }) }); if (!response.ok) { setError(response.status === 401 ? "نشست شما پایان یافته است؛ دوباره وارد شوید." : "گذرواژه فعلی یا گذرواژه جدید معتبر نیست."); return; } router.replace("/login"); } catch { setError("اتصال به سرور برقرار نشد."); } finally { setBusy(false); } }
  return <main className="page-content"><section className="panel password-panel"><h1>تغییر گذرواژه</h1><p>گذرواژه جدید باید حداقل ۱۲ نویسه و شامل حروف بزرگ و کوچک، رقم و نماد باشد. پس از تغییر، همه نشست‌ها بسته می‌شوند.</p><form onSubmit={submit}><label className="form-field">گذرواژه فعلی<input type="password" required autoComplete="current-password" value={current} onChange={(event) => setCurrent(event.target.value)}/></label><label className="form-field">گذرواژه جدید<input type="password" required minLength={12} autoComplete="new-password" value={next} onChange={(event) => setNext(event.target.value)}/></label><label className="form-field">تکرار گذرواژه جدید<input type="password" required minLength={12} autoComplete="new-password" value={confirm} onChange={(event) => setConfirm(event.target.value)}/></label>{error && <p className="login-error" role="alert">{error}</p>}<button className="button button-primary" type="submit" disabled={busy}>{busy ? "در حال ثبت..." : "تغییر گذرواژه"}</button></form></section></main>;
}
