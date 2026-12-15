-- D-2 (review): a request that expired here never runs here again, whatever JulOS says later. When JulOS did not take the end ("expired"), the row stays as a mark:
--   expiring  the end is still to be told to JulOS (the worker tries again every turn); a re-asked request with the same id finds the mark and runs nothing
--   expired   JulOS refused the end for good (4xx but not 404): never tried again; the mark stays for ever so the id still cannot run (JulOS may still hold the request)
alter table mcp_approvals drop constraint mcp_approvals_state_check;
alter table mcp_approvals add constraint mcp_approvals_state_check check (state in ('waiting', 'gone', 'taking', 'cancel', 'expiring', 'expired'));
