using BBTech.Core.Parsing;
using Xunit;

namespace BBTech.Core.Tests
{
    public sealed class ModelGenerationTests
    {
        [Theory]
        [InlineData("T14 Gen 2", "Gen 2")]
        [InlineData("X1 Carbon 9th Gen", "Gen 9")]
        [InlineData("845 G11", "G11")]
        [InlineData("840 G8 Notebook", "G8")]
        [InlineData("5420", "")]
        [InlineData("G5 5590", "G5")]
        [InlineData("XG12A", "")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void The_generation_is_taken_only_from_what_the_name_says(string model, string expected) => Assert.Equal(expected, ModelGeneration.From(model));
    }
}
