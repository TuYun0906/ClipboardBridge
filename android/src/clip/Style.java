package clip;

import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.view.Gravity;
import android.widget.LinearLayout;
import android.widget.TextView;

final class Style {
    static final int INK = 0xff192841, MUTED = 0xff576780, BLUE = 0xff295edd;
    static final int BACKGROUND = 0xfff3f6fb, WHITE = 0xffffffff, TINT = 0xffeaf1ff;
    static final int LINE = 0xffdee5ef, DANGER = 0xffbf3d50;

    static int dp(Context context, float value) {
        return Math.round(value * context.getResources().getDisplayMetrics().density);
    }

    static GradientDrawable surface(Context context, int color, int radius) {
        GradientDrawable shape = new GradientDrawable();
        shape.setColor(color);
        shape.setCornerRadius(dp(context, radius));
        return shape;
    }

    static GradientDrawable outline(Context context, int color, int line, int radius) {
        GradientDrawable shape = surface(context, color, radius);
        shape.setStroke(dp(context, 1), line);
        return shape;
    }

    static android.graphics.drawable.StateListDrawable field(Context context, int fill) {
        android.graphics.drawable.StateListDrawable states = new android.graphics.drawable.StateListDrawable();
        states.addState(new int[]{android.R.attr.state_focused}, outline(context, WHITE, BLUE, 11));
        states.addState(new int[0], surface(context, fill, 11));
        return states;
    }

    static RippleDrawable ripple(Context context, int fill, int radius) {
        return new RippleDrawable(ColorStateList.valueOf(0x233368ea), surface(context, fill, radius), null);
    }

    static android.graphics.drawable.Drawable symbol(Context context, String name, int color, int size) {
        int id = context.getResources().getIdentifier("ic_" + name, "drawable", context.getPackageName());
        android.graphics.drawable.Drawable drawable = context.getDrawable(id).mutate();
        drawable.setTint(color);
        drawable.setBounds(0, 0, dp(context, size), dp(context, size));
        return drawable;
    }

    static void icon(TextView text, String name, int color, int size) {
        text.setCompoundDrawablesRelative(symbol(text.getContext(), name, color, size), null, null, null);
        text.setCompoundDrawablePadding(dp(text.getContext(), 7));
    }

    static void centerIcon(TextView text, String name) {
        // Compound drawables are pinned to the outside of a full-width TextView.
        // A span keeps the glyph beside its label on tablets as well as phones.
        android.text.SpannableString caption = new android.text.SpannableString("  " + text.getText());
        android.graphics.drawable.Drawable glyph = symbol(text.getContext(), name, BLUE, 17);
        caption.setSpan(new android.text.style.ImageSpan(glyph) {
            @Override public void draw(android.graphics.Canvas canvas, CharSequence s, int start, int end,
                    float x, int top, int baseline, int bottom, android.graphics.Paint paint) {
                canvas.save();
                canvas.translate(x, (top + bottom - glyph.getBounds().height()) / 2f);
                glyph.draw(canvas);
                canvas.restore();
            }
        }, 0, 1, android.text.Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        text.setContentDescription(text.getText());
        text.setText(caption);
    }

    static TextView shortcut(Context context, String title, String icon, boolean primary, Runnable run) {
        TextView text = action(context, title, primary, run);
        text.setPadding(dp(context, 3), dp(context, 8), dp(context, 3), dp(context, 8));
        text.setCompoundDrawablesRelative(null, symbol(context, icon, primary ? WHITE : BLUE, 22), null, null);
        text.setCompoundDrawablePadding(dp(context, 5));
        if (!primary) {
            text.setTextColor(INK);
            text.setBackground(new RippleDrawable(ColorStateList.valueOf(0x233368ea), outline(context, WHITE, LINE, 14), null));
        }
        return text;
    }

    static TextView label(Context context, String title, int size, int color, boolean strong) {
        TextView text = new TextView(context);
        text.setText(title);
        text.setTextColor(color);
        text.setTextSize(size);
        if (strong) text.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        return text;
    }

    static TextView action(Context context, String title, boolean primary, Runnable run) {
        TextView text = label(context, title, 14, primary ? WHITE : BLUE, true);
        text.setGravity(Gravity.CENTER);
        text.setMinHeight(dp(context, 43));
        int side = dp(context, 12);
        text.setPadding(side, 0, side, 0);
        text.setBackground(ripple(context, primary ? BLUE : TINT, 12));
        text.setOnClickListener(view -> run.run());
        text.setFocusable(true);
        return text;
    }

    static LinearLayout column(Context context) {
        LinearLayout layout = new LinearLayout(context);
        layout.setOrientation(LinearLayout.VERTICAL);
        return layout;
    }
}
