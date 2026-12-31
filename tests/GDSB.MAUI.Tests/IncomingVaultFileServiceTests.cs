using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class IncomingVaultFileServiceTests
    {
        [Fact]
        public void OnlyTheMostRecentFileIsKeptAndItIsDeliveredOnce()
        {
            var service = new IncomingVaultFileService();
            var newest = new PickedFile("content://second", "segundo.GDSBX");

            service.Publish(new PickedFile("content://first", "primeiro.GDSBX"));
            service.Publish(newest);

            Assert.Same(newest, service.Pending);
            Assert.Same(newest, service.Take());
            Assert.Null(service.Pending);
            Assert.Null(service.Take());
        }

        [Fact]
        public void ThePageIsToldAboutAFileThatArrives()
        {
            var service = new IncomingVaultFileService();
            var arrivals = 0;
            service.Arrived += (_, _) => arrivals++;

            service.Publish(new PickedFile("content://first", "primeiro.GDSBX"));

            Assert.Equal(1, arrivals);
        }
    }
}
