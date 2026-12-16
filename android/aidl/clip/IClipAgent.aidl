package clip;

import clip.IClipEvents;

interface IClipAgent {
    boolean watch(IClipEvents events, boolean listen) = 0;
    boolean writeText(String text) = 1;
    void destroy() = 16777114;
}
