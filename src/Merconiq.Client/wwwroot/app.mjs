import { open } from "./browser/Merconiq.Client.mjs";

const app = await open();
app.start(window.location.origin);
