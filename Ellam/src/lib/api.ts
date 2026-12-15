export const API_URL = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5002";
export async function apiFetch(path: string, options: RequestInit = {}) {
  return fetch(`${API_URL}${path}`, { ...options, credentials: "include", cache: "no-store" });
}
