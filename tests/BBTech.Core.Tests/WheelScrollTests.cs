using BBTech.Core.Input;
using Xunit;

namespace BBTech.Core.Tests
{
    public class WheelScrollTests
    {
        [Fact]
        public void One_notch_of_an_ordinary_wheel_moves_as_before()
        {
            Assert.Equal(48, WheelScroll.Pixels(-120, 3, 600));
            Assert.Equal(-48, WheelScroll.Pixels(120, 3, 600));
        }

        [Fact]
        public void Small_touchpad_messages_move_in_proportion_and_add_up_to_one_notch()
        {
            Assert.Equal(4, WheelScroll.Pixels(-10, 3, 600));
            double total = 0;
            for (int i = 0; i < 12; i++) total += WheelScroll.Pixels(-10, 3, 600);
            Assert.Equal(48, total, 6);
        }

        [Fact]
        public void One_screen_at_a_time_uses_the_visible_height()
        {
            Assert.Equal(584, WheelScroll.Pixels(-120, -1, 600));
            Assert.Equal(0, WheelScroll.Pixels(0, 3, 600));
        }

        [Fact]
        public void A_list_moves_whole_items_and_keeps_the_rest_for_the_next_message()
        {
            int carried = 0;
            Assert.Equal(3, WheelScroll.Items(-120, 3, 10, ref carried));
            Assert.Equal(0, carried);

            int moved = 0;
            for (int i = 0; i < 12; i++) moved += WheelScroll.Items(-10, 3, 10, ref carried);
            Assert.Equal(3, moved);                       // twelve small messages = one notch = three items, not thirty-six
            Assert.Equal(0, carried);
        }

        [Fact]
        public void Turning_back_in_a_list_forgets_the_unused_part()
        {
            int carried = 0;
            Assert.Equal(0, WheelScroll.Items(-30, 3, 10, ref carried));
            Assert.Equal(-30, carried);
            Assert.Equal(-1, WheelScroll.Items(40, 3, 10, ref carried));
            Assert.Equal(0, carried);
        }
    }
}
