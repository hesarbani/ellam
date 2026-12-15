"use client";
import { useState } from "react";
import { useRouter } from "next/navigation";
import { Brand } from "@/components/brand";
import { apiFetch } from "@/lib/api";

export default function LoginPage() {
  const router = useRouter();
  const [username, setUsername] = useState(""); const [password, setPassword] = useState(""); const [loading, setLoading] = useState(false); const [error, setError] = useState("");
  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault(); setLoading(true); setError("");
    try {
      const response = await apiFetch("/api/v1/auth/login", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ username, password }) });
      if (!response.ok) {
        setError(response.status === 401
          ? "نام کاربری یا گذرواژه معتبر نیست."
          : response.status === 429
            ? "تعداد تلاش‌ها زیاد است؛ کمی بعد دوباره تلاش کنید."
          : response.status === 503
            ? "سرویس ورود آماده نیست؛ وضعیت آمادگی API و اتصال SQL را بررسی کنید."
            : response.status >= 500
              ? `خطای داخلی API (کد ${response.status})؛ این پاسخ به‌تنهایی به معنی اشتباه بودن رمز نیست.`
              : response.status === 403
                ? "درخواست ورود توسط تنظیمات امنیتی سرور رد شد؛ Origin و تنظیمات API را بررسی کنید."
                : `ورود انجام نشد (کد ${response.status}). وضعیت API را بررسی کنید.`);
        return;
      }
      router.replace("/"); router.refresh();
    }
    catch { setError("اتصال به سرور برقرار نشد. وضعیت بک‌اند را بررسی کنید."); } finally { setLoading(false); }
  }
  return <main className="login-page"><section className="login-card"><Brand/><h1>ورود به اعلام</h1><p>برای ورود به فضای کاری، اطلاعات حساب خود را وارد کنید.</p><form onSubmit={submit}><label className="form-field" htmlFor="username">نام کاربری<input id="username" autoComplete="username" required value={username} onChange={(event) => setUsername(event.target.value)} /></label><label className="form-field" htmlFor="password">گذرواژه<input id="password" type="password" autoComplete="current-password" required value={password} onChange={(event) => setPassword(event.target.value)} /></label>{error && <p className="login-error" role="alert">{error}</p>}<button type="submit" className="button button-primary" disabled={loading}>{loading ? "در حال ورود..." : "ورود به حساب"}</button></form></section></main>;
}
