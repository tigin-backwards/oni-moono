using System.Text;
using Brutal.VulkanApi;
using OniMoono.Desktop.Vulkan;
using Xunit;

namespace OniMoono.Tests
{
    /// The lost device's fault report (VK_EXT_device_fault, #215) as the log gives it, from a
    /// report made up here: no driver here loses a device on request.
    public unsafe class VkDeviceFaultTests
    {
        static void Put(byte* to, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            for (int i = 0; i < bytes.Length; i++) to[i] = bytes[i];
            to[bytes.Length] = 0;
        }

        [Fact]
        public void AReportListsItsRecordsAndTheirRanges()
        {
            var info = new VkDeviceFaultInfoEXT();
            Put(info.Description, "page fault in shader");
            VkDeviceFaultAddressInfoKHR[] addresses =
            [
                new() { AddressType = VkDeviceFaultAddressTypeKHR.ReadInvalidKHR, ReportedAddress = new VkDeviceAddress(0x1234_5678), AddressPrecision = new Brutal.ByteSize64(0x1000) },
                new() { AddressType = VkDeviceFaultAddressTypeKHR.InstructionPointerFaultKHR, ReportedAddress = new VkDeviceAddress(0xABCD), AddressPrecision = default },
            ];
            var vendor = new VkDeviceFaultVendorInfoKHR { VendorFaultCode = 0x2A, VendorFaultData = -1 };
            Put(vendor.Description, "UTCL2 fault");
            VkDeviceFaultVendorInfoKHR[] vendors = [vendor];

            Assert.Equal(
                "\"page fault in shader\"; 2 address record(s), 1 vendor record(s)\n"
                + "  address ReadInvalid 0x0000000012345678 (0x0000000012345000-0x0000000012345FFF)\n"
                + "  address InstructionPointerFault 0x000000000000ABCD (0x000000000000ABCD-0x000000000000ABCD)\n"
                + "  vendor \"UTCL2 fault\" code 0x000000000000002A data 0xFFFFFFFFFFFFFFFF",
                VkDeviceFault.Describe(info, addresses, vendors));
        }

        [Fact]
        public void AnEmptyReportSaysSo()
            => Assert.Equal("\"\"; 0 address record(s), 0 vendor record(s)", VkDeviceFault.Describe(new VkDeviceFaultInfoEXT(), default, default));
    }
}
