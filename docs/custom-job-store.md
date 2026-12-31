# Writing a job store

For PostgreSQL and SQL Server there is a ready-made store, see
[Jobs in your database](entity-framework-core.md). Read on for anything else.

Implement [`IJobStore`](../JobManagement/Abstractions/Persistence/IJobStore.cs) and register it instead of the
in-memory store:

```csharp
services.AddSingleton<IJobStore, PostgresJobStore>();
```

The engine is a singleton, so the store must be one too and has to be safe to call from several threads.
[`InMemoryJobStore`](../JobManagement/Stores/InMemory/InMemoryJobStore.cs) is a complete reference, and
[`JobStoreContractTests`](../JobManagement.EntityFrameworkCore.Tests/JobStoreContractTests.cs) are tests you can run
against your own store.

## What the engine relies on

| Method | Must guarantee |
|---|---|
| `DequeueAsync` | Selecting a job and leasing it is atomic: two workers never get the same job |
| `DequeueAsync` | Returns queued jobs, scheduled jobs that are due, **and running jobs whose lease expired** |
| `CreateAsync` | Throws if the id already exists, for example because of the primary key |
| `TryCreateAsync` | Inserts the job unless its id exists, atomically. Optional if `CreateAsync` throws as above |
| `MarkRunningAsync`, `CompleteAsync`, `FailAsync` | Save the snapshot only while the caller holds the lease, otherwise return `false` |
| `CompleteAsync`, `FailAsync` | Release the lease together with saving the snapshot |
| `RenewLeaseAsync` | The lease ends `additionalTime` from now; returns `false` if it was lost |
| `CancelAsync` | Changes unfinished jobs only, and removes the lease so that a running worker notices |
| `PauseAsync`, `ResumeAsync` | Optional. Without them, pausing throws `NotSupportedException` |

Running jobs with an expired lease were left behind by a crashed worker. Return them unchanged; the engine records the
lost attempt and applies the retry policy. A store that skips them loses jobs.

## Example: PostgreSQL

Store the whole job as JSON (`JsonSerializer.Serialize(job)` round-trips) and copy the values you search by into
columns. Statuses are `Scheduled = 0`, `Queued = 1` and `Running = 2`.

```sql
CREATE TABLE jobs (
    id               uuid PRIMARY KEY,
    type             text NOT NULL,
    status           integer NOT NULL,
    priority         integer NOT NULL,
    created_at       timestamptz NOT NULL,
    run_at           timestamptz,
    document         jsonb NOT NULL,
    lease_token      text,
    lease_expires_at timestamptz
);

CREATE INDEX jobs_ready ON jobs (priority DESC, COALESCE(run_at, created_at)) WHERE status IN (0, 1, 2);
```

`TryCreateAsync`. Return `true` if one row was inserted. Recurring jobs rely on it: every process inserts the same id for
a run, and only one may succeed. Keep finished jobs for longer than the `CatchUpWindow` of your recurring jobs.

```sql
INSERT INTO jobs (id, type, status, priority, created_at, run_at, document)
VALUES (@id, @type, @status, @priority, @createdAt, @runAt, @document)
ON CONFLICT (id) DO NOTHING;
```

`DequeueAsync`. `SKIP LOCKED` lets workers pass over a job that another one is just taking:

```sql
UPDATE jobs
SET lease_token = @token, lease_expires_at = now() + @leaseDuration
WHERE id = (
    SELECT id
    FROM jobs
    WHERE (status IN (1, 2) OR (status = 0 AND run_at <= now()))
      AND (lease_expires_at IS NULL OR lease_expires_at <= now())
    ORDER BY priority DESC, COALESCE(run_at, created_at)
    LIMIT 1
    FOR UPDATE SKIP LOCKED
)
RETURNING document;
```

`CompleteAsync` and `FailAsync`. Return `true` if one row was updated. `MarkRunningAsync` is the same without clearing
the lease:

```sql
UPDATE jobs
SET status = @status, run_at = @runAt, document = @document, lease_token = NULL, lease_expires_at = NULL
WHERE id = @id AND lease_token = @token AND lease_expires_at > now();
```

`RenewLeaseAsync`:

```sql
UPDATE jobs
SET lease_expires_at = now() + @additionalTime
WHERE id = @id AND lease_token = @token AND lease_expires_at > now();
```

`CancelAsync`, `PauseAsync` and `ResumeAsync` change the status in the column and in the document. In a transaction,
read the row with `SELECT ... FOR UPDATE`, decide the next status, and write the job back with the lease cleared:

```csharp
JobStatus next = JobStatus.Cancelled;   // CancelAsync. For PauseAsync: JobStatus.Paused

if (next == job.State.Status || !job.CanTransitionTo(next))
{
    return false;                       // nothing to do, or not allowed
}

job = job.TransitionTo(next, now);
```

`ResumeAsync` must return `false` unless the job is `Paused`. The next status is `Scheduled` if `RunAtUtc` is still
ahead, otherwise `Queued`.
