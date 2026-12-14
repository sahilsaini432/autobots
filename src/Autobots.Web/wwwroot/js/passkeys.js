// Passkey ceremonies. The page posts to the web app, which passes each call to the API.
// A passkey needs a secure context (HTTPS or localhost) and a browser that supports WebAuthn JSON helpers.
const supported = () =>
  window.PublicKeyCredential &&
  PublicKeyCredential.parseCreationOptionsFromJSON &&
  PublicKeyCredential.parseRequestOptionsFromJSON;

const token = () => document.querySelector("input[name=__RequestVerificationToken]")?.value ?? "";

async function post(path, fields = {}) {
  const body = new URLSearchParams({ __RequestVerificationToken: token(), ...fields });
  return fetch(path, { method: "POST", body, credentials: "same-origin" });
}

function showError(message) {
  const box = document.getElementById("passkey-error");
  if (!box) return;
  box.textContent = message;
  box.hidden = false;
}

async function registerPasskey(name) {
  const response = await post("/passkeys/creation-options");
  if (!response.ok) throw new Error("Could not start.");
  const options = PublicKeyCredential.parseCreationOptionsFromJSON(await response.json());
  const credential = await navigator.credentials.create({ publicKey: options });
  const saved = await post("/passkeys/register", { credential: JSON.stringify(credential.toJSON()), name });
  if (!saved.ok) throw new Error("The passkey was not saved.");
  location.assign("/settings");
}

async function signInWithPasskey() {
  const response = await post("/passkeys/request-options");
  if (!response.ok) throw new Error("Could not start.");
  const options = PublicKeyCredential.parseRequestOptionsFromJSON(await response.json());
  const credential = await navigator.credentials.get({ publicKey: options });
  const result = await post("/passkeys/sign-in", { credential: JSON.stringify(credential.toJSON()) });
  if (!result.ok) throw new Error("Passkey sign-in failed.");
  location.assign("/");
}

const registerForm = document.getElementById("passkey-register");
if (registerForm) {
  if (supported()) registerForm.hidden = false;
  else document.getElementById("passkey-unsupported").hidden = false;
  registerForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    try {
      await registerPasskey(new FormData(registerForm).get("name"));
    } catch (error) {
      showError(error.name === "NotAllowedError" ? "The request was cancelled." : error.message);
    }
  });
}

const signInButton = document.getElementById("passkey-sign-in");
if (signInButton) {
  if (supported()) signInButton.hidden = false;
  signInButton.addEventListener("click", async () => {
    try {
      await signInWithPasskey();
    } catch (error) {
      showError(error.name === "NotAllowedError" ? "The request was cancelled." : error.message);
    }
  });
}
