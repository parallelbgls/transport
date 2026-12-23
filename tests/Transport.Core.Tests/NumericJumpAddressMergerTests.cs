namespace Transport.Tests
{

    public class NumericJumpAddressMergerTests
    {
        [Fact]
        public void Merge_SmallGapWithinJumpBudget_Merges()
        {
            NumericJumpAddressMerger merger = new NumericJumpAddressMerger { JumpBytes = 20, MaxLength = 250 };
            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "a1", Area = "4X", Address = 40001, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a2", Area = "4X", Address = 40010, DataType = DataType.UInt16 }
            };

            IReadOnlyList<ReadPlan> result = merger.Merge(addresses);

            Assert.Single(result);
            Assert.Equal(40001, result[0].StartAddress);
            Assert.Equal(10, result[0].Quantity);
        }

        [Fact]
        public void Merge_GapExceedsJumpBudget_Splits()
        {
            NumericJumpAddressMerger merger = new NumericJumpAddressMerger { JumpBytes = 10, MaxLength = 250 };
            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "a1", Area = "4X", Address = 40001, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a2", Area = "4X", Address = 40010, DataType = DataType.UInt16 }
            };

            IReadOnlyList<ReadPlan> result = merger.Merge(addresses);

            Assert.Equal(2, result.Count);
        }

        [Fact]
        public void Merge_MergedGroupExceedsMaxLength_Skips()
        {
            NumericJumpAddressMerger merger = new NumericJumpAddressMerger { JumpBytes = 200, MaxLength = 10 };
            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "a1", Area = "4X", Address = 100, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a2", Area = "4X", Address = 101, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a3", Area = "4X", Address = 102, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a4", Area = "4X", Address = 103, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a5", Area = "4X", Address = 110, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a6", Area = "4X", Address = 111, DataType = DataType.UInt16 },
            };

            IReadOnlyList<ReadPlan> result = merger.Merge(addresses);

            Assert.True(result.Count >= 2);
        }

        [Fact]
        public void Merge_ZeroJumpBudget_BehavesLikeContiguous()
        {
            NumericJumpAddressMerger merger = new NumericJumpAddressMerger { JumpBytes = 0, MaxLength = 250 };
            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "a1", Area = "4X", Address = 100, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "a2", Area = "4X", Address = 102, DataType = DataType.UInt16 }
            };

            IReadOnlyList<ReadPlan> result = merger.Merge(addresses);

            Assert.Equal(2, result.Count);
        }
    }
}
