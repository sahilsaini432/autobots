import { useEffect, useEffectEvent } from "react";
import { Outlet, useNavigate } from "react-router-dom";
import { desktopBridge } from "../../lib/platform/desktop";
import { CallCard, CallReturnBar } from "./CallCard";

/** Pages outside the shell keep an ongoing call in reach. */
export function CallLayout() {
  const navigate = useNavigate();
  useDesktopMenu();
  return (
    <div className="flex h-full flex-col">
      <CallReturnBar />
      <div className="min-h-0 flex-1">
        <Outlet />
      </div>
      <CallCard onSettings={() => navigate("/app?settings=voice")} />
    </div>
  );
}

/**
 * The desktop app's Back, Forward and Settings… menu items, which the shell answers on its own
 * pages. Its other commands act on the chat, so they stay with the shell.
 */
function useDesktopMenu() {
  const navigate = useNavigate();
  const step = useEffectEvent((delta: number) => void navigate(delta));
  const openSettings = useEffectEvent(() => void navigate("/app?settings=general"));
  useEffect(() => {
    const bridge = desktopBridge();
    const offCommand = bridge?.menu?.onCommand((command) => {
      if (command === "back") step(-1);
      if (command === "forward") step(1);
    });
    const offSettings = bridge?.settings?.onOpen(() => openSettings());
    return () => {
      offCommand?.();
      offSettings?.();
    };
  }, []);
}
