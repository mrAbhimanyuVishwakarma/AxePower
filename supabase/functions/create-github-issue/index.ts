// Hardened GitHub issue proxy for signed-in AxePower users.
// Secrets live only in Supabase Edge Function secrets (GITHUB_ISSUE_TOKEN), never in the client app.

import { createClient } from "npm:@supabase/supabase-js@2";

const MAX_TITLE_LEN = 120;
const MAX_BODY_LEN = 10000;
const MAX_ISSUES_PER_HOUR = 3;
const TARGET_REPO = Deno.env.get("GITHUB_ISSUE_REPO") ?? "mrAbhimanyuVishwakarma/AxePower_Download";

// New projects expose a JSON dictionary of secret keys; older ones the legacy service_role key.
function secretKey(): string | undefined {
  const keys = Deno.env.get("SUPABASE_SECRET_KEYS");
  if (keys) {
    const parsed = JSON.parse(keys) as Record<string, string>;
    return parsed["default"] ?? Object.values(parsed)[0];
  }
  return Deno.env.get("SUPABASE_SERVICE_ROLE_KEY") ?? undefined;
}

function scrubSecrets(input: string): string {
  return input
    .replace(/(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9_]{16,}/g, "[REDACTED_GH_TOKEN]")
    .replace(/github_pat_[A-Za-z0-9_]{20,}/g, "[REDACTED_GH_PAT]")
    .replace(/sb_(?:publishable|secret)_[A-Za-z0-9_\-]+/g, "[REDACTED_SB_KEY]")
    .replace(/Bearer\s+[A-Za-z0-9\-._~+/]+=*/gi, "Bearer [REDACTED]")
    .replace(/eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}/g, "[REDACTED_JWT]")
    .replace(/[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}/gi, "[REDACTED_EMAIL]")
    .replace(/[A-Za-z]:\\Users\\[^\\\r\n]+/gi, "C:\\Users\\[USER]");
}

Deno.serve(async (req: Request) => {
  if (req.method !== "POST") {
    return new Response(JSON.stringify({ error: "Method not allowed" }), { status: 405 });
  }

  const githubToken = Deno.env.get("GITHUB_ISSUE_TOKEN");
  const supabaseUrl = Deno.env.get("SUPABASE_URL");
  const serviceRoleKey = secretKey();

  if (!githubToken || !supabaseUrl || !serviceRoleKey) {
    return new Response(JSON.stringify({ error: "Issue reporting is not configured on the server." }), { status: 503 });
  }

  const authHeader = req.headers.get("Authorization") ?? "";
  const jwt = authHeader.startsWith("Bearer ") ? authHeader.slice(7).trim() : "";
  if (!jwt) {
    return new Response(JSON.stringify({ error: "Sign in required to submit an issue." }), { status: 401 });
  }

  const admin = createClient(supabaseUrl, serviceRoleKey, {
    auth: { persistSession: false, autoRefreshToken: false },
  });
  const { data: userData, error: userErr } = await admin.auth.getUser(jwt);
  if (userErr || !userData?.user) {
    return new Response(JSON.stringify({ error: "Invalid or expired session." }), { status: 401 });
  }

  const userId = userData.user.id;
  const oneHourAgo = new Date(Date.now() - 60 * 60 * 1000).toISOString();

  const { count, error: countErr } = await admin
    .from("issue_reports")
    .select("id", { count: "exact", head: true })
    .eq("user_id", userId)
    .gte("created_at", oneHourAgo);

  if (countErr) {
    return new Response(JSON.stringify({ error: "Rate-limit check failed." }), { status: 500 });
  }
  if ((count ?? 0) >= MAX_ISSUES_PER_HOUR) {
    return new Response(JSON.stringify({ error: "Rate limit reached (max 3 issues per hour)." }), { status: 429 });
  }

  let payload: { title?: string; description?: string; diagnostics?: string };
  try {
    payload = await req.json();
  } catch {
    return new Response(JSON.stringify({ error: "Invalid JSON payload." }), { status: 400 });
  }

  const cleanTitle = scrubSecrets((payload.title ?? "").trim()).slice(0, MAX_TITLE_LEN);
  const cleanDescription = scrubSecrets((payload.description ?? "").trim()).slice(0, 3000);
  const cleanDiagnostics = scrubSecrets((payload.diagnostics ?? "").trim()).slice(0, 6500);

  if (cleanTitle.length < 4) {
    return new Response(JSON.stringify({ error: "Please enter a brief issue title (at least 4 characters)." }), { status: 400 });
  }

  const { data: profile } = await admin
    .from("profiles")
    .select("username")
    .eq("id", userId)
    .maybeSingle();

  const reporter = profile?.username ? `@${profile.username}` : "Signed-in AxePower user";
  const body = [
    `Reported from AxePower by ${reporter}`,
    "",
    "### Description",
    cleanDescription || "_No additional description provided._",
    "",
    "### Redacted System & Error Summary",
    "```text",
    cleanDiagnostics || "No diagnostics attached.",
    "```",
  ].join("\n").slice(0, MAX_BODY_LEN);

  const ghRes = await fetch(`https://api.github.com/repos/${TARGET_REPO}/issues`, {
    method: "POST",
    headers: {
      Authorization: `Bearer ${githubToken}`,
      Accept: "application/vnd.github+json",
      "Content-Type": "application/json",
      "User-Agent": "AxePower-IssueProxy",
    },
    body: JSON.stringify({
      title: `[App Report] ${cleanTitle}`,
      body,
      labels: ["bug", "from-app"],
    }),
  });

  if (!ghRes.ok) {
    return new Response(JSON.stringify({ error: "GitHub rejected the issue request." }), { status: 502 });
  }

  const ghIssue = await ghRes.json();
  await admin.from("issue_reports").insert({
    user_id: userId,
    github_issue_number: ghIssue.number ?? null,
    github_issue_url: ghIssue.html_url ?? null,
  });

  return new Response(JSON.stringify({
    issueNumber: ghIssue.number,
    issueUrl: ghIssue.html_url,
  }), {
    status: 201,
    headers: { "Content-Type": "application/json" },
  });
});
