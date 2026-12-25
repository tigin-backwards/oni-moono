using System.Text;
using OniMoono.Desktop.Vulkan;
using Xunit;
using static OniMoono.Desktop.Vulkan.Vk;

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
            VkDeviceFaultAddressInfoEXT[] addresses =
            [
                new() { AddressType = VkDeviceFaultAddressTypeEXT.ReadInvalidEXT, ReportedAddress = 0x1234_5678, AddressPrecision = 0x1000 },
                new() { AddressType = VkDeviceFaultAddressTypeEXT.InstructionPointerFaultEXT, ReportedAddress = 0xABCD, AddressPrecision = default },
                new() { AddressType = VkDeviceFaultAddressTypeEXT.WriteInvalidEXT, ReportedAddress = 0x2000, AddressPrecision = 0x1000 },
            ];
            var vendor = new VkDeviceFaultVendorInfoEXT { VendorFaultCode = 0x2A, VendorFaultData = ulong.MaxValue };
            Put(vendor.Description, "UTCL2 fault");
            VkDeviceFaultVendorInfoEXT[] vendors = [vendor];

            Assert.Equal(
                "\"page fault in shader\"; 3 address record(s), 1 vendor record(s)\n"
                + "  address ReadInvalid 0x0000000012345678 (0x0000000012345000-0x0000000012345FFF)\n"
                + "  address InstructionPointerFault 0x000000000000ABCD (0x000000000000ABCD-0x000000000000ABCD)\n"
                + "  address WriteInvalid 0x0000000000002000 (0x0000000000002000-0x0000000000002FFF)\n"
                + "  vendor \"UTCL2 fault\" code 0x000000000000002A data 0xFFFFFFFFFFFFFFFF",
                VkDeviceFault.Describe(info, addresses, vendors));
        }

        [Fact]
        public void AnEmptyReportSaysSo()
            => Assert.Equal("\"\"; 0 address record(s), 0 vendor record(s)", VkDeviceFault.Describe(new VkDeviceFaultInfoEXT(), default, default));
    }
}
