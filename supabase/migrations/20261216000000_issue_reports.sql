-- Rate-limiting table for automated GitHub issue reports from signed-in AxePower users.
-- Only the create-github-issue Edge Function (service_role) reads and writes this table.

create table if not exists public.issue_reports (
  id                  uuid        primary key default gen_random_uuid(),
  user_id             uuid        not null references auth.users (id) on delete cascade,
  github_issue_number integer,
  github_issue_url    text,
  created_at          timestamptz not null default now()
);

create index if not exists issue_reports_user_created_idx
  on public.issue_reports (user_id, created_at desc);

alter table public.issue_reports enable row level security;
revoke all on public.issue_reports from public, anon, authenticated;
