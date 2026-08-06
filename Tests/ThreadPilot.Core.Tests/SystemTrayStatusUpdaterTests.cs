namespace ThreadPilot.Core.Tests
{
    using Moq;
    using ThreadPilot.Services;

    public sealed class SystemTrayStatusUpdaterTests
    {
        [Fact]
        public async Task UpdateContextMenuAsync_DiagnosticsHidden_DoesNotResolvePerformanceService()
        {
            var harness = new Harness();
            var updater = harness.CreateUpdater(performanceFactory: () => throw new InvalidOperationException("Performance service should not be resolved."));

            await updater.UpdateContextMenuAsync(harness.Tray.Object, Harness.PassThroughDispatcher);

            harness.Tray.Verify(x => x.UpdateProfiles(It.IsAny<IEnumerable<string>>()), Times.Once);
            harness.Tray.Verify(x => x.UpdateSystemStatus(It.IsAny<double>(), It.IsAny<double>()), Times.Never);
        }

        [Fact]
        public async Task UpdateContextMenuAsync_MarshalsEveryTrayMutationThroughTheDispatcher()
        {
            var harness = new Harness();
            var updater = harness.CreateUpdater(performanceFactory: () => throw new InvalidOperationException("Performance service should not be resolved."));
            var dispatchedCallCount = 0;
            var undispatchedTrayCalls = 0;
            var insideDispatcher = false;

            harness.Tray
                .Setup(x => x.UpdateProfiles(It.IsAny<IEnumerable<string>>()))
                .Callback(() =>
                {
                    if (!insideDispatcher)
                    {
                        undispatchedTrayCalls++;
                    }
                });

            await updater.UpdateContextMenuAsync(harness.Tray.Object, action =>
            {
                dispatchedCallCount++;
                insideDispatcher = true;
                try
                {
                    action();
                }
                finally
                {
                    insideDispatcher = false;
                }

                return Task.CompletedTask;
            });

            Assert.Equal(0, undispatchedTrayCalls);
            Assert.Equal(1, dispatchedCallCount);
        }

        [Fact]
        public async Task UpdateStatusAsync_DiagnosticsHidden_DoesNotRequestLightweightMetrics()
        {
            var harness = new Harness();
            var updater = harness.CreateUpdater(performanceFactory: () => throw new InvalidOperationException("Performance service should not be resolved."));

            var updated = await updater.UpdateStatusAsync(harness.Tray.Object, Harness.PassThroughDispatcher);

            Assert.True(updated);
            Assert.False(updater.ShouldRunPerformanceStatusUpdates);
            harness.Tray.Verify(x => x.UpdateSystemStatus(It.IsAny<double>(), It.IsAny<double>()), Times.Never);
        }

        private sealed class Harness
        {
            public static Task PassThroughDispatcher(Action action)
            {
                action();
                return Task.CompletedTask;
            }

            public Mock<ISystemTrayService> Tray { get; } = new(MockBehavior.Strict);

            public Harness()
            {
                this.Tray
                    .Setup(x => x.UpdateProfiles(It.IsAny<IEnumerable<string>>()));
            }

            public SystemTrayStatusUpdater CreateUpdater(Func<IPerformanceMonitoringService> performanceFactory) =>
                new(new Lazy<IPerformanceMonitoringService>(performanceFactory));
        }
    }
}
