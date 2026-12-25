using System;
using System.Text;
using System.Threading.Tasks;
using static OniMoono.Desktop.Vulkan.Vk;

namespace OniMoono.Desktop.Vulkan
{
    /// What the driver says faulted when the device is lost (VK_EXT_device_fault, #215): a
    /// lost device's failing call only reports an earlier hang, so its stack says nothing of
    /// the cause. Asked once, on the thread that saw the loss, before the game quits.
    internal static unsafe class VkDeviceFault
    {
        /// How long the report may take: a driver that does not answer on a lost device leaves
        /// its call behind, and the game quits without it.
        const int WaitMs = 2000;

        /// The driver's report (counts, then the records), or why there is none; never throws.
        public static string Query(VulkanDevice device)
        {
            try
            {
                var ask = Task.Run(() => Ask(device));
                return ask.Wait(WaitMs) ? ask.Result : $"no answer from vkGetDeviceFaultInfoEXT within {WaitMs} ms";
            }
            catch (Exception e)
            {
                return $"vkGetDeviceFaultInfoEXT failed: {e.GetBaseException().Message}";
            }
        }

        static string Ask(VulkanDevice device)
        {
            var counts = new VkDeviceFaultCountsEXT();
            var r = device.Fn.vkGetDeviceFaultInfoEXT(device.Handle, &counts, null);
            if (r != VkResult.Success) return $"vkGetDeviceFaultInfoEXT (counts) returned {r}";
            int addresses = (int)Math.Clamp(counts.AddressInfoCount, 0, 256), vendors = (int)Math.Clamp(counts.VendorInfoCount, 0, 256);
            var addressInfos = new VkDeviceFaultAddressInfoEXT[addresses];
            var vendorInfos = new VkDeviceFaultVendorInfoEXT[vendors];
            counts = new VkDeviceFaultCountsEXT { AddressInfoCount = (uint)addresses, VendorInfoCount = (uint)vendors };
            var info = new VkDeviceFaultInfoEXT();
            fixed (VkDeviceFaultAddressInfoEXT* a = addressInfos)
            fixed (VkDeviceFaultVendorInfoEXT* v = vendorInfos)
            {
                info.AddressInfos = addresses > 0 ? a : null;
                info.VendorInfos = vendors > 0 ? v : null;
                r = device.Fn.vkGetDeviceFaultInfoEXT(device.Handle, &counts, &info);
            }
            if (r != VkResult.Success && r != VkResult.Incomplete) return $"vkGetDeviceFaultInfoEXT returned {r}";
            return Describe(info, addressInfos.AsSpan(0, (int)Math.Min((uint)addresses, counts.AddressInfoCount)), vendorInfos.AsSpan(0, (int)Math.Min((uint)vendors, counts.VendorInfoCount)));
        }

        /// The report as log lines: the description, then each address record (its type and the
        /// range its precision leaves) and each vendor record.
        public static string Describe(in VkDeviceFaultInfoEXT info, ReadOnlySpan<VkDeviceFaultAddressInfoEXT> addresses, ReadOnlySpan<VkDeviceFaultVendorInfoEXT> vendors)
        {
            var s = new StringBuilder();
            fixed (byte* d = info.Description) s.Append('"').Append(Text(d)).Append('"');
            s.Append($"; {addresses.Length} address record(s), {vendors.Length} vendor record(s)");
            foreach (var a in addresses)
            {
                ulong address = a.ReportedAddress, precision = Math.Max(1, a.AddressPrecision);
                // A power of two (VUID): the address is somewhere in the aligned block around it.
                ulong low = address & ~(precision - 1), high = address | (precision - 1);
                s.Append($"\n  address {a.AddressType.ToString().Replace("EXT", "")} 0x{address:X16} (0x{low:X16}-0x{high:X16})");
            }
            foreach (var v in vendors)
            {
                var vendor = v;
                s.Append($"\n  vendor \"{Text(vendor.Description)}\" code 0x{(ulong)vendor.VendorFaultCode:X16} data 0x{(ulong)vendor.VendorFaultData:X16}");
            }
            return s.ToString();
        }

        static string Text(byte* p)
        {
            int n = 0;
            while (n < 256 && p[n] != 0) n++;
            return Encoding.UTF8.GetString(p, n);
        }
    }
}
