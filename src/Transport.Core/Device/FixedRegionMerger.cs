namespace Transport
{

    /// <summary>
    ///     固定区域合并策略（对标 Modbus.Net AddressCombinerStatic）。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         按用户显式声明的固定读取区域分组。
    ///         同一区域内的地址共享一次大块读取，结果切片分回各点。
    ///     </para>
    ///     <para>
    ///         典型场景：非标 Modbus RTU 设备只认固定的几条大块命令
    ///         （如 40001×128、40201×128、40401×128），
    ///         但需要读取的数据点分散在这些大块中。
    ///     </para>
    ///     <para><b>不在任何 Region 内的地址：抛出 <see cref="TransportException"/> 提醒用户补全配置。</b></para>
    /// </remarks>
    public class FixedRegionMerger : IAddressMerger
    {
        /// <summary>
        ///     用户声明的固定读取区域。
        ///     所有请求地址必须落在至少一个 Region 的范围内。
        /// </summary>
        public IReadOnlyList<ReadRegion> Regions { get; init; } = Array.Empty<ReadRegion>();

        /// <inheritdoc />
        /// <exception cref="TransportException">
        ///     有地址不在任何 Region 内时抛出，提示用户补全配置。
        /// </exception>
        public IReadOnlyList<ReadPlan> Merge(IReadOnlyList<AddressDescriptor> addresses)
        {
            if (addresses.Count == 0)
                return Array.Empty<ReadPlan>();

            if (Regions.Count == 0)
                throw new TransportException(
                    ErrorCode.InvalidParameter,
                    "FixedRegionMerger 未配置任何 ReadRegion。请设置 Regions 属性。");

            Dictionary<int, List<AddressDescriptor>> regionMembers = new Dictionary<int, List<AddressDescriptor>>();
            for (int i = 0; i < Regions.Count; i++)
                regionMembers[i] = new List<AddressDescriptor>();

            List<AddressDescriptor> unmatched = new List<AddressDescriptor>();

            foreach (AddressDescriptor addr in addresses)
            {
                bool matched = false;
                for (int i = 0; i < Regions.Count; i++)
                {
                    ReadRegion region = Regions[i];
                    if (addr.Address >= region.StartAddress &&
                        addr.Address < region.StartAddress + region.Quantity)
                    {
                        regionMembers[i].Add(addr);
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                    unmatched.Add(addr);
            }

            if (unmatched.Count > 0)
            {
                string addrList = string.Join(", ",
                    unmatched.Select(a => $"{a.Area}:{a.Address} (Id={a.Id})"));
                throw new TransportException(
                    ErrorCode.InvalidParameter,
                    $"以下地址不在任何 ReadRegion 内，请补全 FixedRegionMerger.Regions 配置：{addrList}");
            }

            List<ReadPlan> plans = new List<ReadPlan>();
            for (int i = 0; i < Regions.Count; i++)
            {
                List<AddressDescriptor> members = regionMembers[i];
                if (members.Count == 0)
                    continue;

                ReadRegion region = Regions[i];
                plans.Add(new ReadPlan
                {
                    Area = region.Area,
                    StartAddress = region.StartAddress,
                    Quantity = region.Quantity,
                    Members = members.ToArray()
                });
            }

            return plans;
        }
    }

    /// <summary>
    ///     固定读取区域定义。
    /// </summary>
    public class ReadRegion
    {
        /// <summary>
        ///     区域（如 "4X", "3X"）
        /// </summary>
        public string Area { get; init; } = string.Empty;

        /// <summary>
        ///     区域起始地址
        /// </summary>
        public int StartAddress { get; init; }

        /// <summary>
        ///     要读取的寄存器/线圈总数
        /// </summary>
        public int Quantity { get; init; }
    }
}
