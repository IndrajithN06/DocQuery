-- DocQuery vector storage. Run once in the Supabase SQL Editor.
create schema if not exists extensions;
create extension if not exists vector with schema extensions;

create table if not exists public.document_chunks (
    id            bigint generated always as identity primary key,
    user_id       text not null,
    document_id   uuid not null,
    document_name text not null,
    page_number   integer not null,
    content       text not null,
    embedding     extensions.vector(768) not null
);

create index if not exists document_chunks_owner_idx
    on public.document_chunks (user_id, document_id);

-- Only the API (secret key) may touch this table. RLS with no policies blocks browser keys.
alter table public.document_chunks enable row level security;
revoke all on public.document_chunks from anon, authenticated;
grant select, insert, delete on public.document_chunks to service_role;

create or replace function public.match_document_chunks(
    query_embedding   extensions.vector(768),
    match_user_id     text,
    match_document_id uuid default null,
    match_count       integer default 3
)
returns table (content text, document_name text, page_number integer, score real)
language sql stable
set search_path = public, extensions
as $$
    select c.content, c.document_name, c.page_number,
           (1 - (c.embedding <=> query_embedding))::real
    from public.document_chunks c
    where c.user_id = match_user_id
      and (match_document_id is null or c.document_id = match_document_id)
    order by c.embedding <=> query_embedding
    limit match_count;
$$;

create or replace function public.list_user_documents(match_user_id text)
returns table (document_id uuid, document_name text)
language sql stable
set search_path = public
as $$
    select c.document_id, min(c.document_name)
    from public.document_chunks c
    where c.user_id = match_user_id
    group by c.document_id
    order by min(c.id);
$$;

revoke execute on function public.match_document_chunks from public, anon, authenticated;
revoke execute on function public.list_user_documents from public, anon, authenticated;
grant execute on function public.match_document_chunks to service_role;
grant execute on function public.list_user_documents to service_role;
