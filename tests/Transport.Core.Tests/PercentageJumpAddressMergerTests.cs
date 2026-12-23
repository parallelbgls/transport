namespace Transport.Tests
{

    public class PercentageJumpAddressMergerTests
    {
        [Fact]
        public void Merge_PercentageCalculatesJumpBudget()
        {
            PercentageJumpAddressMerger merger = new PercentageJumpAddressMerger { Percentage = 200, MaxLength = 250 };
            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "a1", Area = "4X", Address = 40001, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a2", Area = "4X", Address = 40010, DataType = DataType.UInt16 }
            };

            IReadOnlyList<ReadPlan> result = merger.Merge(addresses);
            Assert.Equal(2, result.Count);
        }

        [Fact]
        public void Merge_ZeroPercentage_NoJump()
        {
            PercentageJumpAddressMerger merger = new PercentageJumpAddressMerger { Percentage = 0, MaxLength = 250 };
            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "a1", Area = "4X", Address = 100, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a2", Area = "4X", Address = 102, DataType = DataType.UInt16 }
            };

            IReadOnlyList<ReadPlan> result = merger.Merge(addresses);
            Assert.Equal(2, result.Count);
        }

        [Fact]
        public void Merge_LargePercentage_Merges()
        {
            PercentageJumpAddressMerger merger = new PercentageJumpAddressMerger { Percentage = 1000, MaxLength = 250 };
            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "a1", Area = "4X", Address = 40001, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a2", Area = "4X", Address = 40010, DataType = DataType.UInt16 }
            };

            IReadOnlyList<ReadPlan> result = merger.Merge(addresses);
            Assert.Single(result);
        }
    }
}
