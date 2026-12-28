# Local SQL comparison

To reproduce, temporarily insert this method inside `SqlServerIntegrationTests`. With a disposable SQL Server configured per the test README, run `ACCEPT_EULA=Y dotnet test tests/MiniBus.Persistence.Sql.Tests --filter FullyQualifiedName~Outbox_MeasureStrategies --logger "console;verbosity=detailed"`. Remove the method afterwards. Results are in the [scaling guide](../../../docs/scaling-on-azure.md#size-the-outbox-dispatcher).

Each case warms one row. The stopwatch excludes seeding and the final SQL check. Grouping models one fixed delay per ten compatible sends. The prototype bulk update assumes first attempts and successful sends in a private schema. These two cases estimate round-trip savings only. The timer case exercises the bounded drain method with discrete arrivals between calls.

```csharp
    [SqlServerFact]
    public async Task Outbox_MeasureStrategies()
    {
        foreach (var mode in new[] { "sequential", "four", "group", "write", "owners", "timer" })
        {
            await using var db = await _fixture.CreateDatabaseAsync(o =>
            {
                o.DispatcherMaxConcurrency = mode is "four" or "timer" ? 4 : 1;
                o.DispatcherBatchSize = mode == "owners" ? 25 : 100;
            });
            async Task Seed(int count)
            {
                await using var session = await db.CreateSessionAsync();
                await session.CommitAsync(db.CreateInboxMessage(Guid.NewGuid().ToString()),
                    Enumerable.Range(0, count).Select(_ => CreateOutboxOperation()).ToArray());
            }
            var transport = new CallbackOutboxDispatcher(_ => Task.Delay(10));
            var dispatcher = db.CreateOutboxDispatcher(transport);
            await Seed(1);
            Assert.Equal(1, await dispatcher.DispatchPendingAsync());
            for (int i = 0; i < 3; i++)
            {
                await Seed(mode == "timer" ? i == 0 ? 600 : 300 : 100);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                if (mode == "owners")
                {
                    Assert.Equal(100, (await Task.WhenAll(Enumerable.Range(0, 4)
                        .Select(_ => db.CreateOutboxDispatcher(transport).DispatchPendingBatchesAsync(4)))).Sum());
                }
                else if (mode is "write" or "group")
                {
                    var store = db.CreateOutboxStore();
                    var rows = await store.ClaimPendingAsync(100);
                    Assert.Equal(100, rows.Count);
                    foreach (var group in rows.Chunk(10))
                    {
                        if (mode == "group")
                        {
                            await Task.Delay(10);
                            foreach (var row in group)
                                Assert.True(await store.TryMarkDispatchedAsync(row.Id, row.AttemptCount));
                        }
                        else
                        {
                            foreach (var row in group)
                                await Task.Delay(10);
                            var ids = string.Join(",", group.Select(row => $"'{row.Id}'"));
                            await db.ExecuteNonQueryAsync($"UPDATE {db.OutboxTableName} SET DispatchedUtc = SYSUTCDATETIME(), ClaimedUtc = NULL WHERE AttemptCount = 1 AND ClaimedUtc IS NOT NULL AND Id IN ({ids})");
                        }
                    }
                }
                else
                {
                    Assert.Equal(mode == "timer" ? new[] {500,400,300}[i] : 100,
                        await dispatcher.DispatchPendingBatchesAsync(mode == "timer" ? 5 : 1));
                }
                watch.Stop();
                var pending = await db.QueryStringsAsync($"SELECT OutgoingMessageId FROM {db.OutboxTableName} WHERE DispatchedUtc IS NULL");
                Assert.Equal(mode == "timer" && i == 0 ? 100 : 0, pending.Count);
                Console.WriteLine($"{mode} {i} {watch.ElapsedMilliseconds}ms pending {pending.Count}");
            }
        }
    }
```
