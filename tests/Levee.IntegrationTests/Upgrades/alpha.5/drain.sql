do $levee$
begin
  -- Asked only once the function exists: the expression is planned whole, so a missing function would fail it either way.
  if to_regprocedure('public.levee_runtime()') is not null then
    if public.levee_runtime() = 'drain' then
    raise exception 'drain is the app''s runtime role, which reads one scope at a time: a drain reads every scope''s audit'
      using hint = 'Create a role of its own for the drain (create role levee_drain login ...), and grant it this.';
    end if;
  end if;
end $levee$;
grant usage on schema public to drain;
grant select on public.levee_audit, public.levee_audit_aggregate to drain;
grant select, insert, update on public.levee_event_cursor to drain;
grant select, insert on public.levee_event_rejected to drain;
drop policy if exists levee_drain_drain on public.levee_audit;
create policy levee_drain_drain on public.levee_audit for select to drain using (true);
drop policy if exists levee_drain_drain on public.levee_audit_aggregate;
create policy levee_drain_drain on public.levee_audit_aggregate for select to drain using (true);
